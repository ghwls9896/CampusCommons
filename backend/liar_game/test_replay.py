"""Exercise Unity's upload → start → new room flow with a real synthetic PDF."""
import asyncio
from unittest.mock import patch

import httpx
import pytest
from fastapi import FastAPI

from . import app as game, rooms
from .check_api import study_pdf


@pytest.mark.parametrize('fail_once', [False, True])
def test_repeat_upload_and_play_are_scoped_to_owner_file_and_pages(monkeypatch, fail_once):
    async def run():
        async def player(request):
            return request.headers['test-player']

        app = FastAPI()
        app.include_router(rooms.router(None, player))
        monkeypatch.setenv('LIAR_LLM_MODEL', 'gemma-4-E4B-it')
        monkeypatch.setenv('LIAR_LLM_API_URL', 'mock')
        monkeypatch.setattr(rooms, 'enabled', lambda: True)
        pdf = study_pdf()
        calls = []

        def model(*args, **kwargs):
            calls.append(kwargs['schema']['required'])
            if fail_once and len(calls) <= 2:
                return {}
            return {'a': dict(term='Stack', passage='S1'), 'b': dict(term='Queue', passage='S1')}

        async with httpx.AsyncClient(transport=httpx.ASGITransport(app=app), base_url='https://test/v1/liar/api/') as c:
            async def post(path, who='host', **body):
                return await c.post(path, headers={'test-player': who}, json=body)

            async def upload(sid, who='host', content=pdf, **params):
                return await c.post('upload', params=dict(model_select=True, session_id=sid, **params),
                                    headers={'test-player': who, 'content-type':'application/pdf'}, content=content)

            sid = (await post('team-room?seat=7')).json()['session_id']
            with patch.object(game, 'llm_json', side_effect=model), \
                    patch.object(rooms, 'parse_upload', wraps=rooms.parse_upload) as parse:
                a, b = await asyncio.gather(upload(sid), upload(sid))
                assert a.is_success and b.is_success and a.json() == b.json()
                assert parse.call_count == 1
                assert (await upload(sid, 'guest')).status_code == 403
                if fail_once:
                    assert (await post('start', session_id=sid)).status_code == 422
                    assert (await upload(sid)).is_success and parse.call_count == 1
                first, retried = await asyncio.gather(post('start', session_id=sid), post('start', session_id=sid))
                assert first.is_success and first.json() == retried.json()
                assert (await upload(sid)).is_success
                assert (await upload(sid, content=pdf + b'\n')).status_code == 409
                assert len(calls) == (3 if fail_once else 1)
                old = game.get_session(sid).game
                ids = dict(session_id=sid, round_id=old.id, turn=1)
                assert (await post('chat', text='첫 판에서만 보여야 해', **ids)).is_success
                extra = [dict(line, round=2, text=f"새로운 단서 {i}") for i, line in enumerate(old.lines)]
                with patch.object(rooms, 'generate_extra', return_value=extra) as prefetch, \
                        patch.object(rooms.TeamRound, 'save_reward'):
                    for i in range(2, 8):
                        assert (await post('next', progress=i, **ids)).is_success
                    await asyncio.sleep(0)
                    assert (await post('vote', candidate=old.liar, **ids)).json()['correct']
                    with patch.object(game, 'llm_json', side_effect=AssertionError('repeated model request')):
                        host = (await post('team-room?seat=7')).json()
                        sid2 = host['session_id']
                        assert sid != sid2
                        invite = dict(code=host['code'], team=True)
                        assert (await post('join?seat=8', 'guest', **invite)).is_success
                        dup = (await upload(sid2)).json()
                        assert dup['session_id'] == sid2 and dup['code'] == host['code'] and parse.call_count == 1
                        data = (await post('start', session_id=sid2)).json()
                        other = (await post('join','guest', **invite)).json()
                        assert data['lines'] == other['lines'] and data['round_id'] == other['round_id']
                        assert data['chat'] == '' and 'liar' not in data and 'result' not in other
                        new = game.get_session(sid2).game
                        assert new.id != old.id and new.progress == 1 and old.progress == 7
                        assert [x['speaker'] for x in new.lines] == list(range(6))
                        assert new.liar != old.liar and new.lines[new.liar]['text'] == old.lines[old.liar]['text']
                        assert {l['text'] for l in new.lines} == {l['text'] for l in old.lines}
                        ids2 = dict(session_id=sid2, round_id=new.id, turn=1)
                        for i in range(2, 8):
                            assert (await post('next', progress=i, **ids2)).is_success
                        turn2 = (await post('again', **ids2)).json()
                        assert turn2['lines'][new.liar]['text'] == extra[old.liar]['text']
                        assert prefetch.await_count == 1
                for who, content, query in [('other', pdf, {}), ('host', pdf, dict(start_page=1,end_page=1)),
                                            ('host', pdf + b'\n', {})]:
                    fresh = (await post('team-room?seat=7', who)).json()['session_id']
                    before = len(calls)
                    assert (await upload(fresh, who, content, **query)).is_success
                    assert (await post('start', who, session_id=fresh)).is_success
                    assert len(calls) == before + 1
    asyncio.run(run())
