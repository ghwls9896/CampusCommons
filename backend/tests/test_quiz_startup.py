"""Two real seats and a delayed relay, with synthetic PDFs and no external traffic."""
import asyncio
from contextlib import contextmanager
import json
import threading
from types import SimpleNamespace

import httpx
import pytest

import duel
import hosted_quiz
import quiz
from app import Settings
from hosted_quiz import OregonQuiz
from quiz import QuizError
from test_generation_latency import Relay, local_game
from test_lobby import MOVE
from test_quiz import lecture_pdf, pdf, result


class ColdRelay(Relay):
    wake_on_entry = OregonQuiz.wake_on_entry

    def __init__(self, failures=(), **kwargs):
        super().__init__(failures, **kwargs)
        self.wakes = 0
        self.started = threading.Event()
        self.ready = threading.Event()

    async def _wake(self):
        self.wakes += 1
        self.started.set()
        while not self.ready.is_set():
            await asyncio.sleep(.005)
        return True


@contextmanager
def connect(game, user):
    with game.client.websocket_connect('/v1/lobby/ws', headers={
            'Authorization': 'Bearer ' + game.credentials[user]}) as socket:
        try:
            yield socket
        finally:
            # Exercise server-driven close; TestClient can otherwise cancel
            # the handler before it joins the three member tasks on teardown.
            socket.send_bytes(b'close')
            while (frame := socket.receive())['type'] != 'websocket.close':
                assert frame['type'] == 'websocket.send'
            assert frame['code'] == 1003


def test_two_authenticated_lobby_accounts_share_early_wake_with_seats(monkeypatch):
    relay = ColdRelay()
    game = local_game(monkeypatch, relay)
    with game.client, connect(game, 0) as first:
        assert first.receive_json()['type'] == 'welcome'
        assert not relay.started.is_set()
        with connect(game, 1) as second:
            assert second.receive_json()['type'] == 'welcome'
            assert relay.started.wait(.6), 'relay still asleep until someone sits'
            game.pair()
            assert relay.wakes == 1 and relay.paths == []
            relay.ready.set()


def test_entering_quiz_space_wakes_without_a_second_player_or_periodic_loop(monkeypatch):
    relay = ColdRelay()
    game = local_game(monkeypatch, relay)
    with game.client, connect(game, 0) as first:
        assert first.receive_json()['type'] == 'welcome'
        first.send_json(MOVE)
        assert not relay.started.wait(.08)
        first.send_json(dict(MOVE, seq=3, x=200))
        assert relay.started.wait(.6)
        relay.ready.set()
        for seq in range(4, 9):
            first.send_json(dict(MOVE, seq=seq, x=202))
        assert relay.wakes == 1 and relay.paths == []


def test_both_private_uploads_wait_for_readiness_before_budget_or_forwarding(monkeypatch):
    relay = ColdRelay()
    game = local_game(monkeypatch, relay)
    with game.client:
        game.pair()
        assert relay.started.wait(.6)
        other = lecture_pdf([f'Lecture {i}: queue and stack order differ.' for i in range(4)])
        assert game.upload(0).is_success and game.upload(1, material=other).is_success
        try:
            assert game.state(0)['phase'] == 'generating'
            assert not relay.paths, 'PDF sent to sleeping upstream'
        finally:
            relay.ready.set()
        for i in (0, 1):
            assert game.wait('playing', i)['remaining_ms'] == 15000
        assert relay.wakes == 1
        assert relay.paths.count('/reserve') == relay.paths.count('/v1/quizzes') == 2


def test_cancellation_does_not_cancel_shared_wake_or_leak_pdf(monkeypatch):
    relay = ColdRelay()
    game = local_game(monkeypatch, relay)
    with game.client:
        game.pair()
        assert game.upload(0).is_success
        assert game.client.delete('/v1/duel/seat', headers=game.tickets[0]).is_success
        relay.ready.set()
        assert game.join(0, 0).is_success
        assert game.upload(0).is_success and game.upload(1).is_success
        game.wait('playing')
        assert relay.wakes == 1
        assert relay.paths == ['/reserve', '/v1/quizzes']


def test_failed_wake_never_reserves_and_can_be_retried(monkeypatch):
    relay = ColdRelay()
    async def down():
        return False
    monkeypatch.setattr(relay, '_wake', down)
    game = local_game(monkeypatch, relay)
    with game.client:
        game.pair()
        assert game.upload(0).is_success and game.upload(1).is_success
        assert '출제 서버' in game.wait('error')['message']
        assert not relay.paths
        relay.ready.set()
        monkeypatch.setattr(relay, '_wake', ColdRelay._wake.__get__(relay))
        game.retry()
        game.wait('playing')
        assert relay.paths == ['/reserve', '/v1/quizzes']


@pytest.mark.parametrize('status,code', [(408,'upload_timeout'), (408,None)])
def test_relay_upload_timeout_is_retryable_and_rechecks_budget(monkeypatch, status, code):
    relay = Relay([(status, code)])
    monkeypatch.setattr(duel, 'GENERATION_RETRY_DELAYS', (0, 0))
    game = local_game(monkeypatch, relay)
    with game.client:
        game.pair()
        assert game.upload(0).is_success and game.upload(1).is_success
        assert game.wait('playing')['remaining_ms'] == 15000
        assert relay.paths == ['/reserve', '/v1/quizzes'] * 2


PRIMARY = 'gemini-3.5-flash-lite'
RECOVERY = 'gemini-3.1-flash-lite'


def simulate_provider(monkeypatch, outcomes):
    # One call here represents one already authorized Oregon request.
    now = [1000.]
    monkeypatch.setattr(quiz, 'time', SimpleNamespace(monotonic=lambda: now[0]))
    # Keep worker-local availability state private to this test.
    monkeypatch.setattr(quiz, 'quiz_capacity', quiz.QuizCapacity())
    seen = []
    responses = iter(outcomes)
    def provider(req):
        model = req.url.path.split('/')[-1].split(':')[0]
        seen.append(model)
        body = json.loads(req.content)
        assert body['generationConfig']['thinkingConfig'] == {'thinkingLevel': 'minimal'}
        assert 'schema' in body['generationConfig']['responseFormat']['text']
        status = next(responses)
        if status != 200:
            return httpx.Response(status, json={'error': {'message':'private'}})
        return httpx.Response(200, json={'candidates':[{'finishReason':'STOP',
            'content':{'parts':[{'text':json.dumps(result())}]}}]})

    async def call(level=7):
        async with httpx.AsyncClient(transport=httpx.MockTransport(provider)) as client:
            return await quiz.generate_quiz(pdf(), 3, 'test', Settings().model, client, level)
    return call, seen, now


def test_only_a_real_503_briefly_routes_duel_generation_to_free_recovery(monkeypatch):
    call, seen, now = simulate_provider(monkeypatch, [503, 200, 200, 200])
    with pytest.raises(QuizError) as failure:
        asyncio.run(call())
    assert failure.value.code == 'provider_unavailable' and seen == [PRIMARY]
    now[0] += 1
    assert len(asyncio.run(call())['questions']) == 3
    assert seen == [PRIMARY, RECOVERY]
    asyncio.run(call(None))  # non-duel requests keep their configured model
    now[0] += 15
    asyncio.run(call())
    assert seen == [PRIMARY, RECOVERY, PRIMARY, PRIMARY]


@pytest.mark.parametrize('status', [429, 401, 403, 400, 404, 500])
def test_no_model_rotation_on_limits_or_configuration_errors(monkeypatch, status):
    call, seen, _ = simulate_provider(monkeypatch, [status, 200])
    with pytest.raises(QuizError):
        asyncio.run(call())
    assert seen == [PRIMARY]
    asyncio.run(call())
    assert seen == [PRIMARY, PRIMARY]


def test_recovery_failure_quarantines_the_alternate_without_extra_calls(monkeypatch):
    call, seen, now = simulate_provider(monkeypatch, [503, 503, 503, 200])
    for _ in range(3):
        with pytest.raises(QuizError):
            asyncio.run(call())
        now[0] += 1
    asyncio.run(call())
    assert seen == [PRIMARY, RECOVERY, PRIMARY, PRIMARY]


def test_no_fallback_reservation_on_quota_and_no_pdf_after_denied_retry(monkeypatch):
    monkeypatch.setattr(duel, 'GENERATION_RETRY_DELAYS', (0, 0))
    for status, code in ((429, 'quota_exceeded'), (502, 'provider_unavailable')):
        relay = Relay([(status, code)], deny_second=True)
        game = local_game(monkeypatch, relay)
        with game.client:
            game.pair()
            game.upload(0)
            game.upload(1)
            assert '한도' in game.wait('error')['message']
            assert relay.paths == ['/reserve', '/v1/quizzes'] + (['/reserve'] if status == 502 else [])


def test_health_probe_only_accepts_generator_and_coalesces_two_requests(monkeypatch):
    requests = []
    async def handle(request):
        requests.append(request)
        if len(requests) == 1:
            return httpx.Response(200, text='<html>Starting</html>')
        return httpx.Response(200, json={'status':'ok', 'quiz':{'role':'generator'}})

    real_client = httpx.AsyncClient
    def client():
        return real_client(transport=httpx.MockTransport(handle))
    monkeypatch.setattr(hosted_quiz.httpx, 'AsyncClient', client)
    async def run():
        provider = OregonQuiz('fixture')
        provider.wake_on_entry()
        await asyncio.gather(provider.wait_until_ready(), provider.wait_until_ready())
        await provider.wait_until_ready()
    asyncio.run(run())
    assert len(requests) == 2
    for request in requests:
        assert request.method == 'GET' and str(request.url) == OregonQuiz.ORIGIN + '/healthz'
        assert request.content == b'' and 'X-Quiz-Token' not in request.headers
        assert 'Authorization' not in request.headers


def test_recovery_uses_short_backoff_without_more_calls_or_changing_grading():
    assert len(duel.GENERATION_RETRY_DELAYS) == 2
    first, second = duel.GENERATION_RETRY_DELAYS
    assert 0 < first < second and first + second <= 2
    assert duel.GRADE_RETRY_DELAYS == (1, 3, 12)
