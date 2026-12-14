"""Check the Gemini and Render boundaries with synthetic PDFs only."""
import asyncio
import base64
import json
import threading
from concurrent.futures import ThreadPoolExecutor

import httpx
import pytest
from fastapi.testclient import TestClient

import duel
from app import Settings, create_app
from escape_quiz import generate_sheets
from generation import run_request
from hosted_quiz import OregonQuiz
from quiz import QuizError, generate_quiz, validate_quiz
from test_duel import Game
from test_quiz import lecture_pdf, pdf, result

ESCAPE = '/v1/escape/quizzes?difficulty=timeattack&ranked=true'


def bundle():
    return {'questions': [
        dict(prompt=f'문항 {i}', options=list('ABCD'), correct_index=i%4, source_page=1, source_quote='source')
        for i in range(10)]}


@pytest.mark.parametrize('graphics', [b'', b' 0 0 10 10 re f'])
def test_escape_sends_all_plain_pages_or_keeps_the_original_figures(graphics):
    pages = [f'Unit {n}: a queue removes entries in arrival order.' for n in range(1, 4)]
    doc = lecture_pdf(pages, graphics)
    sent = []

    def handle(request):
        sent.append(request)
        return httpx.Response(200, json={'candidates': [{'finishReason': 'STOP', 'content': {
            'parts': [{'text': json.dumps(bundle())}]}}]})

    async def run():
        async with httpx.AsyncClient(transport=httpx.MockTransport(handle)) as c:
            return await generate_sheets(doc, 3, 'timeattack', Settings(api_key='test'), c)
    assert asyncio.run(run()) == bundle()
    body = json.loads(sent[0].content)
    part = body['contents'][0]['parts'][0]
    if graphics:
        assert base64.b64decode(part['inlineData']['data']) == doc
    else:
        assert json.loads(part['text'].split('\n', 1)[1]) == pages
    assert body['generationConfig']['thinkingConfig']['thinkingLevel'] == 'minimal'
    assert sent[0].extensions['timeout']['read'] == 12


def test_quiz_stalled_provider_has_shorter_deadline_than_seat_lease():
    def handle(request):
        assert request.extensions['timeout']['read'] == 12 < duel.LEASE
        raise httpx.ReadTimeout('stalled')
    async def run():
        async with httpx.AsyncClient(transport=httpx.MockTransport(handle)) as c:
            await generate_quiz(pdf(), 3, 'test', Settings().model, c, 7)
    with pytest.raises(QuizError) as failure:
        asyncio.run(run())
    assert failure.value.code == 'generation_timeout'


@pytest.mark.parametrize('pages,size,expected', [(12, 4500, 12), (24, 4500, 18),
                                                  (4, 2*1024**2, 18), (41, 4500, 30),
                                                  (2, 5*1024**2, 30)])
def test_larger_pdf_keeps_time_to_read(pages, size, expected):
    from quiz import question_read_timeout
    assert question_read_timeout(size, pages) == expected


class Relay(OregonQuiz):
    """Exercise the real reservation and HTTP error mapping without external requests."""
    def __init__(self, failures, deny_second=False):
        super().__init__('test')
        self.failures = list(failures)
        self.deny_second = deny_second
        self.paths = []

    def wake_on_entry(self):
        pass

    def handle(self, req):
        self.paths.append(req.url.path)
        if req.url.path == '/reserve':
            if self.deny_second and len(self.paths) > 1:
                return httpx.Response(429, headers={'X-Quiz-Limit':'minute'})
            return httpx.Response(204)
        if self.failures:
            status, code = self.failures.pop(0)
            return httpx.Response(status, json={'error': {'code': code, 'message':'upstream detail'}})
        if req.url.path == '/v1/escape/quizzes':
            return httpx.Response(200, json=dict(**bundle(), difficulty='timeattack', total_pages=4))
        reply = validate_quiz(result(), 4)
        reply.update(page_range=dict(start_page=1,end_page=4,total_pages=4), target_level=7)
        return httpx.Response(200, json=reply)

    async def _post(self, client, path, **kwargs):
        async with httpx.AsyncClient(transport=httpx.MockTransport(self.handle)) as c:
            return await super()._post(c, path, **kwargs)


def local_game(monkeypatch, relay):
    monkeypatch.setenv('QUIZ_WORKER_TOKEN','fixture')
    game = Game(monkeypatch)
    app = create_app(Settings(), hosted_quiz=relay, lobby_account_transport=httpx.MockTransport(game.accounts.handle))
    game.client = TestClient(app)
    return game


def submit(game, user=0, url=ESCAPE):
    return game.client.post(url, content=game.material, headers={
        'Content-Type':'application/pdf', 'Authorization':'Bearer ' + game.credentials[user]})


@pytest.mark.parametrize('error', [(504, 'generation_timeout'), (502, 'provider_unavailable'),
                                   (502, 'invalid_generation')])
def test_escape_recovers_without_another_upload_and_reserves_every_attempt(monkeypatch, error):
    relay = Relay([error])
    game = local_game(monkeypatch, relay)
    with game.client:
        r = submit(game)
        assert r.status_code == 200, r.text
        assert len(r.json()['questions']) == 10
        assert all(q['correct_index']==-1 and 'source_quote' not in q for q in r.json()['questions'])
    assert relay.paths == ['/reserve', '/v1/escape/quizzes'] * 2


def test_escape_second_reservation_denied_never_sends_second_pdf(monkeypatch):
    relay = Relay([(504, 'generation_timeout')], deny_second=True)
    game = local_game(monkeypatch, relay)
    with game.client:
        assert submit(game).status_code == 429
    assert relay.paths == ['/reserve','/v1/escape/quizzes','/reserve']


def test_duel_timeout_retries_without_restarting_the_other_player(monkeypatch):
    relay = Relay([(504,'generation_timeout')])
    game = local_game(monkeypatch, relay)
    with game.client:
        game.pair()
        assert game.upload(0).is_success
        # Only identical documents in one match may share generation.
        other = lecture_pdf([f'A second lecture with unrelated text {i}' for i in range(4)])
        assert game.upload(1, material=other).is_success
        for i in (0, 1):
            assert game.wait('playing', i)['remaining_ms'] == 15000
    assert relay.paths.count('/v1/quizzes') == relay.paths.count('/reserve') == 3


def test_identical_duel_pdfs_spend_once_and_still_have_private_answers(monkeypatch):
    game = Game(monkeypatch)
    game.daily_limit = 1
    with game.open():
        game.pair()
        game.hold_generation.clear()
        try:
            assert game.upload(0).is_success and game.first_started.wait(1)
            assert game.upload(1).is_success
        finally:
            game.hold_generation.set()
        assert game.wait('playing', 0)['remaining_ms'] == 15000
        assert game.move(0,1,choice=0).is_success
        assert game.state(1)['question']['level'] == 1
        assert game.state(0)['question']['level'] == 2
        assert game.generated == [(4,7)]


def test_repeated_escape_upload_resumes_only_own_unplayed_round(monkeypatch):
    relay = Relay([])
    game = local_game(monkeypatch, relay)
    with game.client:
        first = submit(game).json()
        assert submit(game).json() == first
        assert relay.paths.count('/reserve') == 1
        assert submit(game, 1).json()['round_id'] != first['round_id']
        assert submit(game, url=ESCAPE+'&start_page=2&end_page=4').json()['round_id'] != first['round_id']
        assert game.client.post('/v1/escape/rounds/'+first['round_id']+'/answers',
            headers={'Authorization':'Bearer '+game.credentials[0]},
            json={'sheet':0,'mode':'easy','choice':1}).is_success
        assert submit(game).json()['round_id'] != first['round_id']


def test_another_user_waits_for_one_of_four_slots_instead_of_failing(monkeypatch):
    full, release = threading.Event(), threading.Event()
    in_use = 0

    async def prepare(*args):
        nonlocal in_use
        in_use += 1
        try:
            assert in_use <= 4
            if in_use == 4:
                full.set()
            while not release.is_set():
                await asyncio.sleep(.01)
            return bundle()
        finally:
            in_use -= 1

    monkeypatch.setattr('escape_quiz.generate_sheets', prepare)
    game = Game(monkeypatch)
    game.credentials.extend(game.accounts.issue(n) for n in (4, 5))
    with game.open(), ThreadPoolExecutor(5) as executor:
        work = [executor.submit(submit, game, i) for i in range(4)]
        try:
            assert full.wait(3)
            assert submit(game, 0).status_code == 429  # An in-flight double click is not another job.
            waiting = executor.submit(submit, game, 4)
            with pytest.raises(TimeoutError):
                waiting.result(timeout=.2)
        finally:
            release.set()
        assert all(item.result(timeout=3).status_code == 200 for item in work+[waiting])


@pytest.mark.parametrize('code,status', [
    ('quota_exceeded',429), ('daily_limit',429), ('provider_access',503),
    ('provider_invalid_request',502), ('insufficient_material',422)])
def test_terminal_escape_error_never_spends_another_call(monkeypatch, code, status):
    relay = Relay([(status, code)])
    game = local_game(monkeypatch, relay)
    with game.client:
        r = submit(game)
        assert r.json()['error']['code']==code and 'upstream detail' not in r.text
        assert relay.paths == ['/reserve','/v1/escape/quizzes']


def test_two_short_stalls_can_recover_instead_of_failing_at_the_second(monkeypatch):
    relay = Relay([(504,'generation_timeout'), (504,'generation_timeout')])
    monkeypatch.setattr('escape_quiz.GENERATION_RETRY_DELAYS', (0,0))
    game = local_game(monkeypatch, relay)
    with game.client:
        assert submit(game).is_success
    assert relay.paths == ['/reserve', '/v1/escape/quizzes'] * 3


def test_full_wait_then_503_cannot_trigger_a_third_long_wait(monkeypatch):
    now = [0]
    monkeypatch.setattr('generation.monotonic', lambda: now[0])
    async def run():
        failures = iter([('generation_timeout',504), ('provider_unavailable',502)])
        async def request():
            now[0] += 30
            failure = next(failures, None)
            if failure is None:
                pytest.fail('spent a third generation after a full timeout')
            raise QuizError(failure[0], 'temporary', failure[1])
        with pytest.raises(QuizError, match='try again'):
            await run_request(asyncio.Semaphore(1), request, (0,0), 'try again')
    asyncio.run(run())


def test_slow_combined_attempts_do_not_start_a_third_request(monkeypatch):
    now = [0]
    monkeypatch.setattr('generation.monotonic', lambda: now[0])
    async def run():
        async def request():
            now[0] += 18
            raise QuizError('generation_timeout','timeout',504)
        with pytest.raises(QuizError, match='try again'):
            await run_request(asyncio.Semaphore(1), request, (0,0), 'try again')
        assert now[0] == 36
    asyncio.run(run())


def test_dedupe_does_not_merge_unrelated_same_length_pdfs(monkeypatch):
    game = Game(monkeypatch)
    with game.open():
        game.pair()
        for seat in (0,1):
            doc = lecture_pdf([f'Course {seat} page {i} about distinct concepts.' for i in range(4)])
            assert game.upload(seat, material=doc).is_success
        assert game.wait('playing')['question']
        assert len(game.generated)==2


def test_relay_never_multiplies_a_gateway_reservation(monkeypatch):
    count = 0
    async def stall(*args):
        nonlocal count
        count += 1
        raise QuizError('generation_timeout','time',504)
    monkeypatch.setenv('RENDER_SERVICE_ID','srv-dc922knlot8c73f3negg')
    monkeypatch.setattr('escape_quiz.generate_sheets',stall)
    with TestClient(create_app(Settings(api_key='fixture',access_token='fixture'))) as client:
        r = client.post('/v1/escape/quizzes?difficulty=timeattack',content=pdf(),
                        headers={'X-Quiz-Token':'fixture','Content-Type':'application/pdf'})
        assert r.status_code == 504 and r.json()['error']['code']=='generation_timeout'
        assert count==1
