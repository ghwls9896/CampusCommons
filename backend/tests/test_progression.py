import asyncio
from functools import partial
import json

import httpx
import pytest

from progression import grant_reward, RewardUnavailable


@pytest.mark.parametrize('key', ['sb_secret_test', 'legacy.service.jwt'])
def test_reward_replays_identical_event_after_lost_response(monkeypatch, key):
    requests = []

    def server(request):
        requests.append(request)
        if len(requests) == 1:
            raise httpx.ReadTimeout('response lost')
        return httpx.Response(200, json={'awarded_xp': 4, 'already_awarded': True})

    monkeypatch.setenv('SUPABASE_URL', 'https://project.test')
    monkeypatch.setenv('SUPABASE_SECRET_KEY', key)
    monkeypatch.setattr(httpx, 'AsyncClient', partial(httpx.AsyncClient, transport=httpx.MockTransport(server)))
    assert asyncio.run(grant_reward('user', 'quiz', 'round', 34, '4', True)) == 4
    assert len(requests) == 2 and requests[0].content == requests[1].content
    assert json.loads(requests[1].content) == dict(p_user_id='user', p_source='quiz', p_event_id='round',
                                                  p_units=34, p_mode='4', p_success=True)
    for request in requests:
        assert str(request.url) == 'https://project.test/rest/v1/rpc/game_reward'
        assert request.headers['apikey'] == key
        assert request.headers.get('authorization') == (None if key.startswith('sb_secret_') else 'Bearer ' + key)


def test_missing_receipt_never_reports_granted_xp(monkeypatch):
    monkeypatch.setenv('SUPABASE_URL', 'https://project.test')
    monkeypatch.setenv('SUPABASE_SECRET_KEY', 'sb_secret_test')
    transport = httpx.MockTransport(lambda request: httpx.Response(200, json={'already_awarded': True}))
    monkeypatch.setattr(httpx, 'AsyncClient', partial(httpx.AsyncClient, transport=transport))
    with pytest.raises(RewardUnavailable):
        asyncio.run(grant_reward('user', 'liar', 'round', 1, '', True))


def test_gateway_prefers_scoped_room_credential(monkeypatch):
    def server(request):
        assert str(request.url) == 'https://project.test/functions/v1/room-reward'
        assert request.headers['authorization'] == 'Bearer scoped-fixture'
        assert 'apikey' not in request.headers
        return httpx.Response(200, json={'awarded_xp': 0})
    monkeypatch.setenv('SUPABASE_URL', 'https://project.test')
    monkeypatch.setenv('SUPABASE_SECRET_KEY', 'sb_secret_unused')
    monkeypatch.setenv('SUPABASE_ROOM_REWARD_TOKEN', 'scoped-fixture')
    monkeypatch.setattr(httpx, 'AsyncClient', partial(httpx.AsyncClient, transport=httpx.MockTransport(server)))
    assert asyncio.run(grant_reward('user', 'liar', 'round', 1, '', True)) == 0


def test_restart_preserves_counted_vote_and_holds_credit_until_reveal_deadline(monkeypatch):
    from types import SimpleNamespace
    import progression
    now = 1000
    calls = []
    async def grant(*record):
        calls.append(record)
        return 8
    monkeypatch.setattr(progression, 'grant_reward', grant)
    monkeypatch.setattr(progression, 'time', SimpleNamespace(time=lambda: now))

    async def run():
        nonlocal now
        async with progression.run_reward_delivery(None):
            progression.RoundReward('user', 'liar', 'immutable-round', 1, '', True,
                                    reveal=asyncio.Event(), reveal_delay=60)
        async with progression.run_reward_delivery(None):
            await asyncio.sleep(.01)
            assert not calls
        now += 61
        async with progression.run_reward_delivery(None):
            await asyncio.sleep(.01)
        assert calls == [('user', 'liar', 'immutable-round', 1, '', True)]
        async with progression.run_reward_delivery(None):
            await asyncio.sleep(.01)
        assert len(calls) == 1
    asyncio.run(run())


def test_failed_delivery_recovers_same_account_credit_on_restart(monkeypatch):
    from types import SimpleNamespace
    import progression
    now = 1000
    calls = []
    async def grant(*record):
        calls.append(record)
        if len(calls) == 1:
            raise RewardUnavailable(retryable=True)
        return 5
    monkeypatch.setattr(progression, 'grant_reward', grant)
    monkeypatch.setattr(progression, 'time', SimpleNamespace(time=lambda: now))

    async def run():
        nonlocal now
        async with progression.run_reward_delivery(None):
            receipt = progression.RoundReward('user', 'quiz', 'immutable-round', 40, '7', True)
            await receipt.attempted.wait()
            assert receipt.fields() == {'account_xp': 0, 'reward_status': 'pending'}
        now += 6
        async with progression.run_reward_delivery(None):
            await asyncio.sleep(.01)
        assert calls == [('user', 'quiz', 'immutable-round', 40, '7', True)] * 2
        assert receipt.fields() == {'account_xp': 5, 'reward_status': 'confirmed'}
    asyncio.run(run())


def test_reconnect_during_recovered_delivery_gets_the_original_receipt(monkeypatch):
    import progression
    async def run():
        started, release = asyncio.Event(), asyncio.Event()
        calls = []
        async def grant(*record):
            calls.append(record)
            started.set()
            await release.wait()
            return 7
        monkeypatch.setattr(progression, 'grant_reward', grant)
        record = ('user', 'escape', 'immutable-round', 3, 'medium', True)
        async with progression.run_reward_delivery(None):
            progression.RoundReward(*record, reveal=asyncio.Event())
        async with progression.run_reward_delivery(None):
            await asyncio.wait_for(started.wait(), 1)
            first = progression.RoundReward(*record)
            second = progression.RoundReward(*record)
            release.set()
            await asyncio.wait_for(asyncio.gather(first.attempted.wait(), second.attempted.wait()), 1)
            assert first.fields() == second.fields() == {'account_xp': 7, 'reward_status': 'confirmed'}
        assert calls == [record]
    asyncio.run(run())
