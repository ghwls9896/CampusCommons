"""Two independent clients using the live Unity team protocol."""
import asyncio
from contextlib import asynccontextmanager
from unittest.mock import patch

import httpx
from fastapi import FastAPI

from . import app as game, rooms
from .check_api import generated_round, study_pdf, sample_clues


@asynccontextmanager
async def team():
    app = FastAPI()
    grants = []

    async def authenticate(request):
        uid = request.headers['test-player']
        request.state.nickname = uid
        request.state.level = 12
        request.state.effects = (7, 2)
        return uid

    async def grant(uid, source, event, units, mode, success):
        grants.append((uid, event, success))
        return 8 if success else 3

    app.include_router(rooms.router(None, authenticate))
    async with httpx.AsyncClient(transport=httpx.ASGITransport(app=app), base_url='https://test/v1/liar/api/') as client:
        async def post(path, uid='host', **body):
            return await client.post(path, headers={'test-player': uid}, json=body)

        room = (await post('team-room')).json()
        assert 'code' in room, room
        assert room == (await post('team-room?seat=10')).json()
        sid = room['session_id']
        invite = dict(code=room['code'], team=True)
        assert (await post('join?seat=8', 'friend', **invite)).json()['waiting']
        assert (await post('join', 'old', code=room['code'])).status_code == 409
        outfit = dict(type='appearance', body=1, skin=0, hair=1, hair_color=2,
                      items=['Blouse','','','',''], colors=[1,0,0,0,0])
        await post('seats', 'friend', session_id=sid, appearance=outfit)
        host = dict(outfit, body=0, items=['Shirt', 'Pants', '', '', ''])
        seats = (await post('seats', session_id=sid, appearance=host)).json()
        peer = (await post('seats', 'friend', session_id=sid)).json()
        assert peer['looks'][3]['appearance'] == host
        assert seats['looks'][1] == dict(appearance=outfit, back_rewards=7, shop_fx_mask=2)
        assert seats['host_seat'] == 10 and seats['names'][1] == 'friend'
        pdf = await client.post('upload', params={'session_id':sid}, content=study_pdf(),
                                headers={'test-player':'host', 'content-type':'application/pdf'})
        assert pdf.is_success
        assert (await post('join', 'friend', **invite)).json()['preparing']
        with patch('progression.grant_reward', grant), patch.object(rooms, 'enabled', return_value=True), \
                patch.dict('os.environ', LIAR_LLM_MODEL='test', LIAR_LLM_API_URL='mock'), \
                patch.object(game, 'prepare_dialogue', return_value=generated_round()):
            data = (await post('start', session_id=sid, first_concept='Stack', second_concept='Queue')).json()
            ids = dict(session_id=sid, round_id=data['round_id'], turn=1)
            assert (await post('chat', 'friend', text='함께 추리하자', **ids)).is_success
            chat = (await post('state', **ids)).json()
            assert '함께 추리하자' in chat['chat'] and chat['chat_revision'] == 1
            assert (await post('vote', candidate=1, **ids)).status_code == 409
            for i in range(2,8):
                state = (await post('next', progress=i, **ids)).json()
            assert 59000 <= state['remaining_ms'] <= 60000 and 'result' not in state
            assert (await post('vote', 'friend', candidate=0, **ids)).status_code == 403
            assert (await post('again', 'friend', **ids)).status_code == 403
            yield post, ids, grants


def test_one_shared_extra_turn_and_host_only_choice():
    async def run():
        gate = asyncio.Event()

        async def generate(g, stop):
            await gate.wait()
            return [dict(speaker=i, round=2, text=t) for i,t in enumerate(sample_clues().values())]

        with patch.object(rooms, 'generate_extra', side_effect=generate, create=True) as prefetch:
            async with team() as (post, ids, grants):
                await asyncio.sleep(0)
                assert prefetch.call_count == 1
                assert (await post('again', **ids)).json()['preparing']
                assert (await post('state', 'friend', **ids)).json()['preparing']
                assert (await post('vote', candidate=0, **ids)).status_code == 409
                gate.set()
                await asyncio.sleep(0)
                second = (await post('state', 'friend', **ids)).json()
                assert second['turn'] == 2 and second['progress'] == 1
                assert len(second['lines']) == 6 and 'liar' not in second
                assert '함께 추리하자' in second['chat']
                assert (await post('next', progress=2, **ids)).status_code == 409
                ids['turn'] = 2
                for i in range(2,8):
                    state = (await post('next', progress=i, **ids)).json()
                assert state['remaining_ms'] > 59000
                assert (await post('again', **ids)).status_code == 409
                g = game.get_session(ids['session_id']).game
                result = (await post('vote', candidate=g.liar, **ids)).json()
                assert result['correct']
                assert (await post('vote', candidate=(g.liar+1)%6, **ids)).json()['chosen'] == g.liar
                peer = (await post('state', 'friend', **ids)).json()['result']
                assert peer['correct'] and peer['chosen'] == g.liar
                await asyncio.sleep(.05)
                assert sorted(grants) == [('friend',g.id,True), ('host',g.id,True)]
                assert prefetch.call_count == 1
    asyncio.run(run())


def test_timeout_and_failed_preparation_leave_no_fake_vote():
    async def run():
        with patch.object(rooms, 'generate_extra', side_effect=OSError(), create=True):
            async with team() as (post, ids, grants):
                await asyncio.sleep(0)
                assert (await post('state', **ids)).json()['extra'] == 'failed'
                with patch.object(rooms, 'time') as clock:
                    clock.monotonic.return_value = 10**12
                    expired = (await post('state', 'friend', **ids)).json()['result']
                    assert expired['chosen'] == -1 and expired['timed_out']
                    assert (await post('vote', candidate=0, **ids)).json()['timed_out']
                assert not grants
    asyncio.run(run())


def test_extra_generation_rejects_punctuation_only_rewrites_and_reuses_roles():
    import re
    previous, _ = generated_round()
    calls = []

    def model(config, prompt, keys, *, review, retry, timeout, client=None):
        if review:
            assert '[첫 턴의 발언]' in prompt
            return {k: True for k in keys}
        calls.append("".join(keys))
        for key in keys:
            assert previous[int(key) - 1]['text'] in prompt
            assert previous[5 if key != '6' else 0]['text'] not in prompt
        return {key: previous[0]['text'] + '!' if key == '1' and not retry else sample_clues()[key]
                for key in keys}

    g = game.Round('r', 'Stack', 'Queue', 5, previous, {}, sources=('A', 'B'),
                   answer_pattern=re.compile('Stack|Queue'))
    with patch.dict('os.environ', LIAR_LLM_MODEL='gemma-4-E4B-it'), \
            patch.object(game, 'dialogue_model_call', side_effect=model):
        lines = game.extra_clues(g)
    assert [entry['text'] for entry in lines] == list(sample_clues().values())
    assert [entry['round'] for entry in lines] == [2] * 6
    assert calls == ['12345', '6', '1']


def test_early_vote_does_not_restart_extra_or_drop_teammate_reward_on_storage_retry():
    async def run():
        async def generate(g, stop):
            return []

        real_reward = rooms.RoundReward
        failed = set()

        def store(member, *args):
            if member == 'friend' and member not in failed:
                failed.add(member)
                raise OSError()
            return real_reward(member, *args)

        with patch.object(rooms, 'generate_extra', side_effect=generate), patch.object(rooms, 'RoundReward', side_effect=store):
            async with team() as (post, ids, grants):
                g = game.get_session(ids['session_id']).game
                await post('vote', candidate=g.liar, **ids)
                for uid in ('host', 'friend'):
                    result = (await post('state', uid, **ids)).json()['result']
                    assert result['correct'] and result['reward_status'] != 'ineligible'
                await asyncio.sleep(.05)
                assert len(grants) == 2
    asyncio.run(run())


def test_immediate_choice_signals_inflight_prefetch_to_stop():
    async def run():
        stops = []

        async def generate(g, stop):
            stops.append(stop)
            await asyncio.sleep(0)
            if stop.is_set():
                raise game.ExtraCancelled()
            return []

        with patch.object(rooms, 'generate_extra', side_effect=generate):
            async with team() as (post, ids, grants):
                await asyncio.sleep(0)
                assert len(stops) == 1 and not stops[0].is_set()
                assert (await post('vote', candidate=1, **ids)).is_success
                assert stops[0].is_set()
                await asyncio.sleep(.05)
    asyncio.run(run())


def test_free_generation_limit_retains_discussion_without_extra_calls():
    async def run():
        with patch.object(rooms, 'generate_extra') as generate:
            async with team() as (post, ids, grants):
                with patch.object(rooms, 'enabled', return_value=False):
                    await asyncio.sleep(0)
                    state = (await post('state', **ids)).json()
                    assert state['extra'] == 'limited' and state['remaining_ms'] > 0
                    assert (await post('again', **ids)).status_code == 409
                    assert (await post('vote', candidate=2, **ids)).is_success
                    await asyncio.sleep(.05)
                assert generate.call_count == 0
    asyncio.run(run())


def test_prefetched_turn_starts_immediately_and_late_poll_receives_second_script():
    async def run():
        lines = [dict(speaker=i, round=2, text=t) for i, t in enumerate(sample_clues().values())]
        with patch.object(rooms, 'generate_extra', return_value=lines) as generate:
            async with team() as (post, ids, grants):
                await asyncio.sleep(0)
                ready = (await post('state', **ids)).json()
                assert ready['extra'] == 'ready' and 'lines' not in ready and 'result' not in ready
                started = (await post('again', **ids)).json()
                assert started['turn'] == 2 and not started['preparing'] and started['lines'] == lines
                assert (await post('state', 'friend', **ids)).json()['lines'] == lines
                assert (await post('vote', candidate=1, **ids)).status_code == 409
                assert generate.call_count == 1
    asyncio.run(run())


def test_gemma_start_combines_facts_and_speech_over_one_private_client(monkeypatch):
    import json
    from .check_api import sample_comparison
    calls = []

    def reply(request):
        assert str(request.url) == game.GEMMA_ENDPOINT and request.headers['Modal-Key'] == 'test'
        body = json.loads(request.content)
        schema = body["response_format"]["json_schema"]["schema"]
        keys = schema["required"]
        calls.append(tuple(keys))
        if keys == ["a", "b"]:
            result = {"a": {"term": "Stack", "passage": "S1"}, "b": {"term": "Queue", "passage": "S1"}}
        elif schema["properties"][keys[0]]["type"] == "boolean":
            assert set(keys) == set(sample_clues()) | set(sample_comparison())
            result = dict.fromkeys(keys, True)
        else:
            prompt = body['messages'][1]['content']
            assert 'liar_explanation' not in prompt and 'common_explanation' not in prompt
            fact = 'liar_explanation' if '6' in keys else 'common_explanation'
            result = {k: sample_comparison()[fact] if k == 'fact' else sample_clues()[k] for k in keys}
        return httpx.Response(200, json={"choices": [{"message": {"content": json.dumps(result)}}]})

    monkeypatch.setenv('LIAR_LLM_API_URL', game.GEMMA_ENDPOINT)
    monkeypatch.setenv('LIAR_LLM_API_KEY', 'test:fixture')
    monkeypatch.setenv('LIAR_LLM_MODEL', 'gemma-4-E4B-it')
    page = ("Stack: Items leave in the reverse of insertion order.\n"
            "Queue: Items leave in insertion order.")
    monkeypatch.setitem(game.SESSIONS, "session-for-synthetic-lecture", game.Session(pages=[page], concept_labels={}))
    client = httpx.Client(transport=httpx.MockTransport(reply))
    with patch.object(httpx, 'Client', return_value=client) as create, \
            patch.object(game.secrets, 'randbelow', side_effect=[0, 5]), \
            patch('urllib.request.build_opener', side_effect=AssertionError("One connection pool per turn")):
        result = game.start(game.StartRequest(session_id="session-for-synthetic-lecture"))
        create.assert_called_once_with(follow_redirects=False, trust_env=False)
    assert len(calls) == 4 and client.is_closed
    assert calls[1:3] == [(*'12345', 'fact'), ('6', 'fact')]
    assert [line['text'] for line in result['lines']] == list(sample_clues().values())
    assert 'liar' not in result and 'concept' not in result


def test_gemma_malformed_group_and_failed_review_only_retry_the_affected_speakers():
    import re
    from .check_api import sample_comparison
    calls = []
    reviews = []

    def respond(config, prompt, keys, **opts):
        if opts['review']:
            reviews.append(set(keys))
            return {key: key != '4' or len(reviews) > 1 for key in keys}
        if not keys[0].isdigit():
            return sample_comparison()
        calls.append(''.join(keys))
        assert ('other-only' in prompt) == ('3' in keys)
        assert ('shared-only' in prompt) == ('3' not in keys)
        assert 'Stack' not in prompt and 'Queue' not in prompt
        # Missing field, rejected fact, leaked term and duplicate within a single batch.
        if len(calls) == 1:
            return {'2': sample_clues()['2'], '4': sample_clues()['4'],
                    '5': '이건 Stack이 맞는 것 같아.', '6': sample_clues()['2'] + '!'}
        return {k: sample_clues()[k] for k in keys}

    with patch.object(game, 'dialogue_model_call', side_effect=respond):
        lines, _ = game.prepare_dialogue(('url', 'key', 'gemma-4-E4B-it'), 'Stack', 'Queue',
                                         'Stack shared-only', 'Queue other-only', 2, re.compile('Stack|Queue'))
    assert calls == ['12456', '3', '1456']
    assert reviews[1] == set('1456')
    assert [line['text'] for line in lines] == list(sample_clues().values())


def test_gemma_redirect_is_not_followed_and_transport_cannot_send_to_another_origin():
    import urllib.error
    import pytest
    calls = []

    def redirect(req):
        calls.append(str(req.url))
        return httpx.Response(307, headers={'location': 'https://other.invalid/elsewhere'})

    with httpx.Client(transport=httpx.MockTransport(redirect), follow_redirects=False) as client:
        def model(url):
            return game.llm_json((url, 'test:key', 'gemma-4-E4B-it'), 'test', schema={},
                                 temperature=0, max_tokens=10, timeout=1, client=client)
        with pytest.raises(urllib.error.HTTPError) as exc:
            model(game.GEMMA_ENDPOINT)
        assert exc.value.code == 307
        with pytest.raises(game.ModelResponseError, match="untrusted_endpoint"):
            model('https://other.invalid')
    assert calls == [game.GEMMA_ENDPOINT]


def test_rolling_generation_limits_across_rooms_and_hosts(monkeypatch):
    async def run():
        app = FastAPI()

        async def player(request):
            return request.headers['test-player']

        app.include_router(rooms.router(None, player))
        async with httpx.AsyncClient(transport=httpx.ASGITransport(app=app), base_url='https://test/v1/liar/api/') as client:
            async def start(host):
                return await client.post('start', headers={'test-player': host}, json={'session_id': sessions[host]})

            sessions = {}
            for host in ('one', 'two', 'three', 'four'):
                room = await client.post('room', headers={'test-player': host})
                sid = room.json()['session_id']
                sessions[host] = sid
                monkeypatch.setitem(game.SESSIONS, sid, game.Session())

            with patch.object(rooms, 'time') as clock, patch.object(rooms, 'enabled', return_value=True) as free, \
                    patch.object(game, 'start', return_value={'round_id': 'mock'}) as generate:
                clock.monotonic.return_value = 100
                free.return_value = False
                assert (await start('one')).status_code == 503
                generate.assert_not_called()
                free.return_value = True
                assert (await start('one')).is_success
                clock.monotonic.return_value = 200
                for _ in range(19):
                    assert (await start('one')).is_success
                assert (await start('one')).status_code == 429
                assert generate.call_count == 20
                for host in ('two', 'three'):
                    for _ in range(20):
                        assert (await start(host)).is_success
                assert (await start('four')).status_code == 429
                clock.monotonic.return_value = 100 + 86400 - .001
                assert (await start('one')).status_code == 429
                assert generate.call_count == 60
                clock.monotonic.return_value = 100 + 86400
                assert (await start('one')).is_success
                assert (await start('four')).status_code == 429
                assert generate.call_count == 61

    asyncio.run(run())


def test_team_prefetch_counts_for_host_and_skips_when_last_generation_is_used(monkeypatch):
    async def run():
        app = FastAPI()

        async def player(request):
            return request.headers['test-player']

        def generate(request):
            lines, comparison = generated_round()
            g = game.Round('mock', 'Queue', 'Stack', 1, lines, comparison)
            game.SESSIONS[request.session_id].game = g
            return dict(round_id=g.id, progress=1, lines=lines, names=game.NAMES)

        app.include_router(rooms.router(None, player))
        async with httpx.AsyncClient(transport=httpx.ASGITransport(app=app), base_url='https://test/v1/liar/api/') as client:
            async def post(path, who='host', **body):
                return await client.post(path, headers={'test-player': who}, json=body)

            async def new_room(path, who='host'):
                room = (await post(path, who)).json()
                sid = room['session_id']
                monkeypatch.setitem(game.SESSIONS, sid, game.Session())
                return sid

            async def discussion(who):
                sid = await new_room('team-room', who)
                assert (await post('start', who, session_id=sid)).is_success
                ids = dict(session_id=sid, round_id='mock', turn=1)
                for progress in range(2, 8):
                    assert (await post('next', who, progress=progress, **ids)).is_success
                await asyncio.sleep(0)
                return (await post('state', who, **ids)).json()

            with patch.object(rooms, 'enabled', return_value=True), patch.object(game, 'start', side_effect=generate), \
                    patch.object(rooms, 'generate_extra', return_value=generated_round()[0]) as extra:
                for host, used in [('host', 18), ('friend', 19)]:
                    sid = await new_room('room', host)
                    for _ in range(used):
                        assert (await post('start', host, session_id=sid)).is_success
                    state = await discussion(host)
                    assert state['extra'] == ('ready' if used == 18 else 'limited')
                    assert state['remaining_ms'] > 0
                    assert (await post('start', host, session_id=sid)).status_code == 429
                extra.assert_awaited_once()

    asyncio.run(run())
