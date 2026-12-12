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

    def model(config, prompt, keys, *, review, retry, timeout):
        if review:
            assert '[첫 턴의 발언]' in prompt
            return {k: True for k in keys}
        assert len(keys) == 1 and keys[0].isdigit()
        key = keys[0]
        calls.append(key)
        assert previous[int(key) - 1]['text'] in prompt
        assert previous[5 if key != '6' else 0]['text'] not in prompt
        if key == '1' and not retry:
            return {key: previous[0]['text'] + '!'}
        return {key: sample_clues()[key]}

    g = game.Round('r', 'Stack', 'Queue', 5, previous, {}, sources=('A', 'B'),
                   answer_pattern=re.compile('Stack|Queue'))
    with patch.dict('os.environ', LIAR_LLM_MODEL='gemma-4-E4B-it'), \
            patch.object(game, 'dialogue_model_call', side_effect=model):
        lines = game.extra_clues(g)
    assert [entry['text'] for entry in lines] == list(sample_clues().values())
    assert [entry['round'] for entry in lines] == [2] * 6
    assert calls == list('1234561')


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
