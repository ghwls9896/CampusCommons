import asyncio
from unittest.mock import patch

import httpx
from fastapi import FastAPI
from . import app as game
from .check_api import study_pdf, generated_round
from .rooms import router, enabled


def test_closed_by_default(monkeypatch):
    monkeypatch.delenv("LIAR_FREE_UNTIL", raising=False)
    assert not enabled()


def test_two_players(monkeypatch):
    grants = []
    async def grant(uid, source, event_id, units, mode, success):
        grants.append((uid, source, event_id, units, mode, success))
        return 8 if success else 3
    monkeypatch.setattr('progression.grant_reward', grant)
    monkeypatch.setattr('liar_game.rooms.VOTING_SECONDS', .1)
    async def run():
        app = FastAPI()
        async def account(request):
            return request.headers['test-player']
        app.include_router(router(None, account))
        async with httpx.AsyncClient(transport=httpx.ASGITransport(app=app), base_url='https://test/v1/liar/api/') as client:
            async def post(path, player='a', **body):
                return await client.post(path, headers={'test-player': player}, json=body)
            doc = await client.post('upload',headers={'test-player':'a'},
                                    files={'pdf':('study.pdf', study_pdf())})
            start = dict(session_id=doc.json()['session_id'], first_concept='Stack', second_concept='Queue')
            assert (await post('start','b',**start)).status_code == 403
            with patch('liar_game.rooms.enabled',return_value=True), patch.dict('os.environ', LIAR_LLM_MODEL='test', LIAR_LLM_API_URL='mock'), patch.object(game,'prepare_dialogue',return_value=generated_round()) as generate:
                initial = (await post('start',**start)).json()
                friend = (await post('join','b',code=initial['code'])).json()
                assert friend['lines']==initial['lines'] and 'liar' not in friend
                assert generate.call_count == 1
            ids = dict(session_id=start['session_id'], round_id=initial['round_id'])
            assert (await post('next','b',progress=2,**ids)).status_code==403
            assert (await post('state','c',**ids)).status_code==403
            for progress in range(2,8):
                assert (await post('next',progress=progress,**ids)).status_code==200
                assert (await post('state','b',**ids)).json()['progress']==progress
            assert (await post('chat','c',text='private',**ids)).status_code==403
            assert (await post('chat','a',text='누구일까?',**ids)).status_code==200
            assert '누구일까?' in (await post('state','b',**ids)).json()['chat']
            assert (await post('join','c',code=initial['code'])).is_success
            correct = game.get_session(start['session_id']).game.liar
            wrong = (correct + 1) % 6
            votes = await asyncio.gather(post('vote',candidate=correct,**ids), post('vote','b',candidate=wrong,**ids))
            assert [v.json()['chosen'] for v in votes] == [correct, wrong]
            assert [v.json()['account_xp'] for v in votes] == [8, 3]
            assert all(v.json()['reward_status'] == 'confirmed' for v in votes)
            replay = await post('vote', candidate=wrong, **ids)
            assert replay.json() == votes[0].json()
            late = (await post('vote', 'c', candidate=correct, **ids)).json()
            assert late['late'] and late['account_xp'] == 0 and late['reward_status'] == 'ineligible'
            assert sorted(grants) == [
                ('a', 'liar', initial['round_id'], 1, '', True), ('b', 'liar', initial['round_id'], 1, '', False)]
    asyncio.run(run())


def test_gemma_inputs_are_private():
    import re
    from .check_api import generated_round
    lines, comparison = generated_round()
    seen = []

    def model(config, prompt, keys, **opts):
        if opts['review']:
            return dict.fromkeys(keys, True)
        if keys[0].isdigit():
            assert len(keys) == 1
            i = int(keys[0])-1
            assert ('minority-only' if i==5 else 'majority-only') in prompt
            assert ('majority-only' if i==5 else 'minority-only') not in prompt
            seen.append(i)
            return {keys[0]: lines[i]['text']}
        return comparison
    with patch.object(game, 'dialogue_model_call', side_effect=model):
        game.prepare_dialogue(('url','key','gemma-4-E4B-it'), 'Stack', 'Queue',
                              'majority-only','minority-only',5,re.compile('Stack|Queue'))
    assert set(seen)==set(range(6))


def test_only_exact_origin_and_current_free_window(monkeypatch):
    from datetime import datetime, timezone, timedelta
    today = datetime.now(timezone.utc).date()
    monkeypatch.setenv('LIAR_FREE_UNTIL', today.isoformat())
    monkeypatch.setenv('LIAR_LLM_API_KEY', 'fixture:fixture')
    monkeypatch.setenv('LIAR_LLM_MODEL', 'gemma-4-E4B-it')
    monkeypatch.setenv('LIAR_LLM_API_URL', game.GEMMA_ENDPOINT)
    assert enabled()
    monkeypatch.setenv('LIAR_LLM_API_URL', 'https://other.modal.run/v1/chat/completions')
    assert not enabled()
    monkeypatch.setenv('LIAR_LLM_API_URL', game.GEMMA_ENDPOINT)
    monkeypatch.setenv('LIAR_FREE_UNTIL', (today-timedelta(days=1)).isoformat())
    assert not enabled()
