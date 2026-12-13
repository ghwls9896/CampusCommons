import asyncio
import time
from unittest.mock import patch

import httpx
from fastapi import FastAPI
from . import app as game
from .check_api import study_pdf, generated_round
from .rooms import router, enabled
from . import rooms


def test_closed_by_default(monkeypatch):
    monkeypatch.delenv("LIAR_FREE_UNTIL", raising=False)
    assert not enabled()


def test_two_players(monkeypatch):
    grants = []
    async def grant(uid, source, event_id, units, mode, success):
        grants.append((uid, source, event_id, units, mode, success))
        return 8 if success else 3
    monkeypatch.setattr('progression.grant_reward', grant)
    async def run():
        app = FastAPI()
        async def account(request):
            return request.headers['test-player']
        app.include_router(router(None, account))
        async with httpx.AsyncClient(transport=httpx.ASGITransport(app=app), base_url='https://test/v1/liar/api/') as client:
            async def post(path, player='a', **body):
                return await client.post(path, headers={'test-player': player}, json=body)
            host = (await post('room')).json()
            assert (await post('room')).json() == host
            code = host['code']
            waiting = (await post('join', 'b', code=code.lower())).json()
            assert waiting['waiting'] and waiting['guest'] and 'concepts' not in waiting
            assert (await post('join', 'c', code='NOT-A-CODE')).status_code == 404
            query = dict(session_id=host['session_id'], start_page=1, end_page=1)
            pdf = study_pdf()
            async def upload(uid, params):
                return await client.post('upload', params=params, content=pdf,
                    headers={'test-player':uid, 'content-type':'application/pdf'})
            assert (await upload('b', query)).status_code == 403
            assert (await upload('a', dict(query, end_page=2))).status_code == 400
            model_doc = await upload('a', dict(query, model_select='true'))
            assert model_doc.is_success and model_doc.json()['concepts'] == []
            doc = await upload('a', query)
            assert doc.status_code == 200 and doc.json()['code'] == code
            assert doc.json()['session_id'] == waiting['session_id']
            assert 'Stack' in doc.json()['concepts']
            start = dict(session_id=doc.json()['session_id'], first_concept='Stack', second_concept='Queue')
            assert (await post('start','b',**start)).status_code == 403
            with patch('liar_game.rooms.enabled',return_value=True), patch.dict('os.environ', LIAR_LLM_MODEL='test', LIAR_LLM_API_URL='mock'), patch.object(game,'prepare_dialogue',return_value=generated_round()) as generate:
                initial = (await post('start',**start)).json()
                assert initial['code'] == code
                assert (await upload('a', query)).status_code == 409
                friend = (await post('join','b',code=code)).json()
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
            # Cross the deadline after the first two ballots have reached reward storage.
            # Disk latency on a CI runner must not decide whether a ballot counts.
            second_accepted = asyncio.Event()
            accepted = set()
            create_reward = rooms.RoundReward
            def record_vote(uid, *args, **kwargs):
                result = create_reward(uid, *args, **kwargs)
                accepted.add(uid)
                if accepted == {'a', 'b'}:
                    second_accepted.set()
                return result
            with patch.object(rooms, 'RoundReward', side_effect=record_vote):
                pending = asyncio.gather(post('vote', candidate=correct, **ids),
                                         post('vote', 'b', candidate=wrong, **ids))
                await asyncio.wait_for(second_accepted.wait(), timeout=10)
                after_deadline = time.monotonic() + rooms.VOTING_SECONDS + 1
                with patch.object(rooms, 'time') as clock:
                    clock.monotonic.return_value = after_deadline
                    late = (await post('vote', 'c', candidate=correct, **ids)).json()
                votes = await pending
            assert [v.json()['chosen'] for v in votes] == [correct, wrong]
            assert [v.json()['account_xp'] for v in votes] == [8, 3]
            assert all(v.json()['reward_status'] == 'confirmed' for v in votes)
            replay = await post('vote', candidate=wrong, **ids)
            assert replay.json() == votes[0].json()
            assert late['late'] and late['account_xp'] == 0 and late['reward_status'] == 'ineligible'
            assert sorted(grants) == [
                ('a', 'liar', initial['round_id'], 1, '', True), ('b', 'liar', initial['round_id'], 1, '', False)]
    asyncio.run(run())


def test_four_stable_seats_per_invitation():
    async def run():
        app = FastAPI()
        async def account(request):
            uid = request.headers['test-player']
            request.state.level = 12 if uid in ("H", "other") else 4
            request.state.nickname = uid
            return uid
        app.include_router(router(None, account))
        async with httpx.AsyncClient(transport=httpx.ASGITransport(app=app), base_url='https://test/v1/liar/api/') as client:
            async def post(path, uid, **body):
                return await client.post(path, headers={'test-player':uid}, json=body)
            room = (await post('room', 'H')).json()
            sid, code = room['session_id'], room['code']
            for who in 'AB':
                assert (await post('join', who, code=code, visit=who)).is_success
            results = await asyncio.gather(*(post('join', uid, code=code, visit=uid) for uid in 'CD'))
            assert sorted(r.status_code for r in results) == [200, 409]
            last, outside = ('C', 'D') if results[0].is_success else ('D', 'C')
            async def seats(uid):
                return (await post('seats', uid, session_id=sid)).json()
            for index, uid in enumerate(['H','A','B',last]):
                assert await seats(uid) == dict(levels=[12,4,4,4],own_seat=index+7, host_seat=7, names=['H','A','B',last])
            assert (await post('seats', outside, session_id=sid)).status_code == 403
            # Rejoining the same room updates the visit and preserves the seat.
            assert (await post('join','A',code=code,visit='new')).is_success
            await post('leave-seat','A',session_id=sid,visit='A')
            assert (await seats('A'))['own_seat'] == 8
            await post('leave-seat','A',session_id=sid,visit='new')
            assert (await seats('B'))['names'] == ['H','','B',last]
            assert (await post('join',outside,code=code)).is_success
            assert (await seats(outside))['own_seat'] == 8
            assert (await seats(last))['own_seat'] == 10
            pdf = await client.post('upload', params={'session_id':sid}, files={'pdf':('study.pdf', study_pdf())},
                                    headers={'test-player':'H'})
            assert pdf.is_success
            with patch('liar_game.rooms.enabled',return_value=True), patch.dict('os.environ', LIAR_LLM_MODEL='test', LIAR_LLM_API_URL='mock'), patch.object(game,'prepare_dialogue',return_value=generated_round()):
                started = await post('start', 'H', session_id=sid, first_concept='Stack', second_concept='Queue')
                assert started.is_success
            assert (await post('join','fifth',code=code)).status_code == 409
            for number, uid in enumerate(['H',outside,'B',last],7):
                assert await seats(uid) == dict(levels=[12,4,4,4],own_seat=number,host_seat=7,names=['H',outside,'B',last])
            separate = (await post('room?seat=10', 'other')).json()
            other_sid, other_code = separate['session_id'], separate['code']
            assert (await post('join?seat=7','A',code=other_code)).is_success
            attempts = await asyncio.gather(*(post('join?seat=9',who,code=other_code) for who in ('P','Q')))
            assert sorted(r.status_code for r in attempts) == [200, 409]
            winner = 'P' if attempts[0].is_success else 'Q'
            assert (await post('join?seat=10','visitor',code=other_code)).status_code == 409
            assert (await post('join?seat=8','visitor',code=other_code)).is_success
            assert (await post('join?seat=8','A',code=other_code)).is_success
            for index, who in enumerate(['A','visitor',winner,'other'], 7):
                state = (await post('seats',who,session_id=other_sid)).json()
                assert state == dict(levels=[4,4,4,12],own_seat=index,host_seat=10,names=['A','visitor',winner,'other'])
            assert (await post('room?seat=6','another')).status_code == 422

    asyncio.run(run())


def test_upload_without_room_keeps_multipart_compatible():
    async def run():
        app = FastAPI()
        async def account(request):
            return 'host'
        app.include_router(router(None, account))
        async with httpx.AsyncClient(transport=httpx.ASGITransport(app=app), base_url='https://test/v1/liar/api/') as client:
            result = await client.post('upload', files={'pdf':('study.pdf', study_pdf())})
            assert result.status_code == 200
            assert result.json()['concepts'] and len(result.json()['code']) == 10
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
            assert keys in (list("12345"), ["6"])
            for key in keys:
                i = int(key) - 1
                assert ('minority-only' if i == 5 else 'majority-only') in prompt
                assert ('majority-only' if i == 5 else 'minority-only') not in prompt
                seen.append(i)
            return {key: lines[int(key) - 1]['text'] for key in keys}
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
