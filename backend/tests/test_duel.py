import asyncio
import json
import threading
import time
from types import SimpleNamespace

import httpx
import pytest
from fastapi.testclient import TestClient

import duel
from app import Settings, create_app
from quiz import QuizError, generate_quiz, validate_quiz
from test_lobby import Accounts
from test_quiz import pdf, result


class Game:
    def __init__(self, monkeypatch):
        monkeypatch.setenv('SUPABASE_URL', 'https://accounts.example.test')
        monkeypatch.setenv('SUPABASE_PUBLISHABLE_KEY', 'sb_publishable_test')
        self.now = 100.
        self.epoch = time.time() - self.now
        monkeypatch.setattr(duel, 'time', SimpleNamespace(monotonic=lambda: self.now,
                                                         time=lambda: self.epoch + self.now))
        self.accounts = Accounts()
        self.credentials = [self.accounts.issue(n) for n in (1, 2, 3)]
        for token, level in zip(self.credentials, (2, 11, 15)):
            self.accounts.profiles[token]['level'] = level
        self.first_started = threading.Event()
        self.generated = []
        self.graded = []
        self.generation_failures = 0
        self.fail_grade_once = False
        self.grade_accuracy = None
        self.hold_generation = threading.Event()
        self.hold_generation.set()
        self.cancelled = threading.Event()
        self.material = pdf(4)
        self.tickets = {}
        self.daily_limit = 30

    def open(self):
        config = Settings(api_key='fixture', access_token='unused', daily_limit=self.daily_limit)
        app = create_app(config, self.generate, self.grade, lobby_account_transport=httpx.MockTransport(self.accounts.handle))
        self.client = TestClient(app)
        return self.client

    async def generate(self, data, pages, key, model, client, target_level):
        self.generated.append((pages, target_level))
        self.first_started.set()
        try:
            while not self.hold_generation.is_set():
                await asyncio.sleep(.01)
        except asyncio.CancelledError:
            self.cancelled.set()
            raise
        if self.generation_failures and pages == 4:
            self.generation_failures -= 1
            raise QuizError('provider_unavailable', 'AI 응답을 기다려 주세요.', 503)
        quiz = result()
        for q in quiz['questions']:
            q['prompt'] = 'PDF %s, 문제 %s' % (pages, q['level'])
        return validate_quiz(quiz, pages)

    async def grade(self, answers, *args):
        self.graded.append([a.answer for a in answers])
        if self.fail_grade_once:
            self.fail_grade_once = False
            raise QuizError('invalid_grading', '다시 채점해 주세요.', 503)
        if self.grade_accuracy is not None:
            return {'grades': [{'level': answer.level, 'criterion_accuracy': [accuracy], 'feedback': '채점했습니다.'}
                               for answer, accuracy in zip(answers, self.grade_accuracy)]}
        return {'grades': [{'level': a.level, 'criterion_scores': [10 if a.answer == '정답' else 5],
                            'feedback': '채점했습니다.'} for a in answers]}

    def join(self, user, slot):
        response = self.client.post(f'/v1/duel/seats/{slot}', headers={'Authorization': 'Bearer ' + self.credentials[user]})
        if response.is_success:
            data = response.json()
            self.tickets[user] = {'Authorization': 'Bearer ' + data['ticket']}
            self.round_id = data['state']['round_id']
        return response

    def state(self, user):
        return self.client.get('/v1/duel/state', headers=self.tickets[user]).json()

    def wait(self, phase, user=0):
        deadline = time.monotonic() + 3
        while time.monotonic() < deadline:
            state = self.state(user)
            if state['phase'] == phase:
                return state
            time.sleep(.01)
        pytest.fail('phase %s not reached; last %r' % (phase, state))

    def upload(self, user, material=None, **query):
        return self.client.post('/v1/duel/pdf', params={'round_id': self.round_id, **query},
                                headers={**self.tickets[user], 'Content-Type': 'application/pdf'},
                                content=material if material is not None else self.material)

    def move(self, user, level, choice=-1, text='', round_id=None):
        return self.client.post('/v1/duel/answer', headers=self.tickets[user],
                                json={'round_id': round_id or self.round_id, 'level': level, 'choice': choice, 'text': text})

    def leave(self, user):
        return self.client.delete('/v1/duel/seat', headers=self.tickets[user])

    def retry(self):
        return self.client.post('/v1/duel/retry', headers=self.tickets[0], params={'round_id': self.round_id})

    def pair(self):
        assert self.join(0, 0).json()['state']['phase'] == 'waiting'
        assert self.join(1, 1).json()['state']['phase'] == 'upload'

    def prepare(self):
        self.pair()
        assert self.upload(0, start_page=1, end_page=3).is_success
        assert self.upload(1).is_success


@pytest.fixture
def game(monkeypatch):
    return Game(monkeypatch)


def test_two_seats_use_private_pdfs_common_level_and_server_scored_results(game):
    with game.open():
        game.pair()
        assert game.upload(0, start_page=1, end_page=3).json()['phase'] == 'upload'
        assert game.state(1)['players'][0]['ready']
        assert game.first_started.wait(2)
        assert game.state(0)["question"] is None
        assert game.upload(1).is_success
        for user, pages in enumerate((3, 4)):
            state = game.wait('playing', user)
            assert state['target_level'] == 7 and state['self_slot'] == user
            assert state['remaining_ms'] == 15_000
            assert state['question'] == {'level': 1, 'prompt': f'PDF {pages}, 문제 1',
                                         'options': ['가','나','다','라'], 'answer_type': 'multiple_choice'}
            assert 'correct_index' not in json.dumps(state) and not state['results']
        assert game.generated == [(3, 7), (4, 7)]
        game.now += 2
        assert game.move(0, 1, choice=0).json()['question']['level'] == 2
        assert game.move(0, 1, choice=3).json()['question']['level'] == 2  # lost response/replay
        assert game.move(0, 3, text='건너뛰기').status_code == 409
        assert game.move(1, 1, choice=2).is_success
        game.now += 4
        assert game.move(0, 2, text='정답').is_success and game.move(1, 2, text='부분점수').is_success
        game.now += 3
        assert game.move(0, 3, text='정답').json()['phase'] == 'grading'
        assert game.state(1)['phase'] == 'playing' and game.state(0)['results'] == []
        game.now += 2
        assert game.move(1, 3, text='정답').is_success
        a = game.wait('results')
        assert a['results'] == game.state(1)['results']
        x, y = a['results']
        assert (x['elapsed_ms'], x['score'], x['correct'], x['accuracy']) == (9000, 30, 3, 100)
        assert (y['elapsed_ms'], y['score'], y['correct'], y['accuracy']) == (11000, 15, 1, 33.3)
        assert [(s['level'], s['score'], s['elapsed_ms']) for s in y['stages']] == [
            (1, 0, 2000), (2, 5, 4000), (3, 10, 5000)]
        assert game.leave(0).status_code == 204
        assert game.state(1)['results'] == a['results']
        assert game.leave(1).status_code == 204
        assert game.join(2, 0).json()['state']['phase'] == 'waiting'


def test_one_seat_denies_files_and_conflicts_rejoin_rotates_only_owner_ticket(game):
    with game.open():
        assert game.client.post('/v1/duel/seats/0').status_code == 401
        assert game.join(0, 0).is_success
        original = game.tickets[0]
        assert game.upload(0).status_code == 409
        assert game.join(1, 0).status_code == 409 and game.join(0, 1).status_code == 409
        assert game.join(0, 0).is_success and original != game.tickets[0]
        assert game.client.delete('/v1/duel/seat', headers=original).status_code == 401
        game.join(1, 1)
        assert game.join(2, 0).status_code == 409 and not game.generated
        assert game.upload(0, b'not pdf').status_code == 422
        assert not game.state(0)['players'][0]['ready']
        assert game.leave(1).status_code == 204
        old = game.round_id
        game.join(2, 1)
        assert old != game.round_id
        assert game.upload(0, round_id=old).status_code == 409
        assert game.move(0, 1, choice=2, round_id=old).status_code == 409


def test_deadlines_expire_without_client_answers_or_local_clock(game):
    with game.open():
        game.prepare()
        game.wait('playing')
        game.now += 15
        assert game.move(0, 1, choice=0).json()['question']['level'] == 2
        assert game.move(0, 2, text='임의' * 200).status_code == 422
        assert game.state(1)['question']['level'] == 2
        game.now += 30
        assert game.state(0)['question']['level'] == 3
        assert game.state(1)['remaining_ms'] == 60_000
        game.now += 30
        game.state(0)
        game.state(1)
        game.now += 30
        results = game.wait('results')['results']
        assert all(r['elapsed_ms'] == 105_000 and r['earned_points'] == 0 and r['xp'] == 0 for r in results)
        assert game.graded == []


def test_precise_accuracy_scores_weights_and_server_timed_xp(game, monkeypatch):
    grants = []
    async def grant(uid, source, event_id, units, mode, success):
        grants.append((str(uid), source, event_id, units, mode, success))
        return 8
    monkeypatch.setattr('progression.grant_reward', grant)
    game.grade_accuracy = [41.25, 72.5]
    with game.open():
        game.prepare()
        game.wait('playing')
        for level, elapsed in enumerate((5_000, 15_000, 55_000), 1):
            if elapsed > 30_000:
                game.now += 25
                game.state(0)
                game.state(1)
                elapsed -= 25_000
            game.now += elapsed / 1000
            assert game.move(0, level, choice=0 if level == 1 else -1, text='' if level == 1 else '답').is_success
            assert game.move(1, level, choice=1 if level == 1 else -1, text='' if level == 1 else '답').is_success
        result = game.wait('results')['results'][0]
        assert (result['earned_points'], result['max_points'], result['accuracy_percent'], result['xp']) == (6.86, 10, 68.62, 61)
        assert [(s['accuracy_percent'], s['earned_points'], s['max_points'], s['elapsed_ms'], s['xp']) for s in result['stages']] == [
            (100, 2, 2, 5_000, 19), (41.25, 1.24, 3, 15_000, 11), (72.5, 3.62, 5, 55_000, 31)]
        results = game.state(1)['results']
        assert [(row['account_xp'], row['reward_status']) for row in results] == [(8, 'confirmed')] * 2
        assert grants == [(game.accounts.profiles[game.credentials[i]]['user_id'], 'quiz',
                           game.round_id, row['xp'], '7', True) for i, row in enumerate(results)]
        wrong = results[1]['stages'][0]
        assert wrong['accuracy_percent'] == wrong['earned_points'] == wrong['xp'] == 0


def test_seat_lease_expiration_frees_chair_and_discards_private_files(game):
    with game.open():
        game.pair()
        game.upload(0)
        game.now += 30
        game.state(1)
        game.now += 16
        remaining = game.state(1)
        assert remaining['phase'] == 'waiting' and remaining['round_id'] != game.round_id
        assert game.client.get('/v1/duel/state', headers=game.tickets[0]).status_code == 401
        assert game.join(2, 0).is_success
        assert not any(player['ready'] for player in game.state(1)['players'])


def test_renewing_the_same_seat_keeps_round_answer_and_original_deadline(game):
    original_expiry = int(game.epoch + game.now) + 15
    game.credentials[0] = game.accounts.issue(1, original_expiry)
    with game.open():
        game.prepare()
        original_round = game.wait('playing')['round_id']
        game.now += 5
        assert game.move(0, 1, choice=0).is_success

        def renew(credential, ticket):
            return game.client.post('/v1/duel/seat/renew', headers={
                'Authorization': 'Bearer ' + credential, 'X-Quiz-Seat-Ticket': ticket,
            })

        ticket = game.tickets[0]['Authorization'].removeprefix('Bearer ')
        assert renew(game.credentials[1], ticket).status_code == 403
        fresh_expiry = original_expiry + 300
        fresh = game.accounts.issue(1, fresh_expiry)
        data = renew(fresh, ticket).json()
        assert data['account_expires_at'] == fresh_expiry and data['ticket'] == ticket
        assert renew(game.credentials[0], ticket).json()['account_expires_at'] == fresh_expiry

        game.now += 11
        state = game.state(0)
        assert state['round_id'] == original_round and game.state(1)['round_id'] == original_round
        assert state['question']['level'] == 2 and state['remaining_ms'] == 19000
        for user in (0, 1):
            assert game.move(user, 2, text='정답').is_success
            assert game.move(user, 3, text='정답').is_success
        assert game.wait('results')['results'][0]['score'] == 30
        assert game.leave(0).status_code == 204
        assert renew(fresh, ticket).status_code == 401


def test_third_account_cannot_take_either_chair_or_change_a_running_match(game):
    with game.open():
        game.prepare()
        original = game.wait('playing')
        for slot in (0, 1):
            denied = game.join(2, slot)
            assert denied.status_code == 409 and denied.json()['error']['code'] == 'seat_taken'
        assert game.state(0) == original
        assert game.state(1)['round_id'] == original['round_id']


@pytest.mark.parametrize('failures', [1, 2])
def test_partial_generation_retries_only_missing_questions(game, monkeypatch, failures):
    monkeypatch.setattr(duel, 'GENERATION_RETRY_DELAYS', (.01, .02))
    with game.open():
        game.generation_failures = failures
        game.prepare()
        for slot in (0, 1):
            status = game.wait('playing', slot)
            assert status['round_id'] == game.round_id and status['remaining_ms'] == 15000
            assert status['question']['prompt'].startswith(f'PDF {slot + 3},')
        assert game.generated.count((3, 7)) == 1
        assert game.generated.count((4, 7)) == failures + 1


def test_invalid_pdf_replacement_keeps_ready_questions_and_allows_retry(game, monkeypatch):
    monkeypatch.setattr(duel, 'GENERATION_RETRY_DELAYS', (0, 0))
    with game.open():
        game.generation_failures = 3
        game.prepare()
        previous = game.wait('error')
        assert previous['players'][0]['ready']
        assert game.upload(0, start_page=8, end_page=9).status_code == 422
        assert game.state(0) == previous
        assert game.retry().is_success
        state = game.wait('playing')
        assert state['question']['prompt'].startswith('PDF 3,')
        assert game.generated == [(3, 7)] + [(4, 7)] * 4


def test_leaving_during_generation_cancels_old_job_before_seat_reuse(game):
    with game.open():
        game.hold_generation.clear()
        game.prepare()
        game.wait('generating')
        assert game.leave(0).status_code == 204
        assert game.cancelled.wait(2)
        remaining = game.state(1)
        assert remaining['phase'] == 'waiting'
        assert game.join(2, 0).json()['state']['round_id'] == remaining['round_id']
        assert not any(p['ready'] for p in game.state(1)['players'])


def test_retry_keeps_successful_pdf_and_reuses_answers_after_grading_failure(game, monkeypatch):
    monkeypatch.setattr(duel, 'GENERATION_RETRY_DELAYS', (0, 0))
    with game.open():
        game.generation_failures = 3
        game.prepare()
        state = game.wait('error')
        assert state['message'] and state['can_upload']
        assert game.retry().is_success
        game.wait('playing')
        assert game.generated == [(3, 7)] + [(4, 7)] * 4
        game.fail_grade_once = True
        for user in (0,1):
            game.move(user, 1, choice=0)
            game.move(user, 2, text='정답')
            game.move(user, 3, text='정답')
        failed = game.wait('error')
        assert not failed['can_upload'] and game.upload(0).status_code == 409
        assert game.retry().is_success
        assert all(r['score'] == 30 for r in game.wait('results')['results'])


def play_with_distinct_answers(game):
    game.prepare()
    game.wait('playing')
    for user in (0, 1):
        assert game.move(user, 1, choice=0).is_success
        assert game.move(user, 2, text='정답' if user == 0 else '다른 답').is_success
        assert game.move(user, 3, text='정답').is_success


@pytest.mark.parametrize('failures', [1, 2, 3, 4])
def test_temporary_grading_failure_retries_only_failed_sheet(game, monkeypatch, failures):
    monkeypatch.setattr(duel, 'GRADE_RETRY_DELAYS', (.01, .02, .03))
    grade = game.grade
    calls = []

    async def intermittent(answers, *args):
        calls.append(answers[0].answer)
        if calls[-1] == '정답' and calls.count('정답') <= failures:
            raise QuizError('provider_unavailable', 'temporary', 502)
        return await grade(answers, *args)

    game.grade = intermittent
    with game.open():
        play_with_distinct_answers(game)
        if failures == 4:
            error = game.wait('error')
            assert calls.count('정답') == 4 and '답안' in error['message']
            assert not error['can_upload'] and not error['results']
            assert game.retry().is_success
        results = game.wait('results')
        assert results['round_id'] == game.round_id
        assert [r['score'] for r in results['results']] == [30, 25]
        assert game.state(1)['review'][1]['answer'] == '다른 답'
        assert game.retry().json()['phase'] == 'results'
        assert calls.count('정답') == failures + 1 and calls.count('다른 답') == 1
        assert len(game.generated) == 2


def test_temporary_grading_failure_does_not_bypass_budget(game, monkeypatch):
    monkeypatch.setattr(duel, 'GRADE_RETRY_DELAYS', (.01, .02, .03))
    game.daily_limit = 4  # Two documents plus the first two grading requests.
    calls = []

    async def unavailable(answers, *args):
        calls.append(answers[0].answer)
        raise QuizError('provider_unavailable', 'temporary', 502)

    game.grade = unavailable
    with game.open():
        play_with_distinct_answers(game)
        assert '한도' in game.wait('error')['message']
        assert sorted(calls) == ['다른 답', '정답']


def test_leaving_cancels_pending_grade_retry(game, monkeypatch):
    monkeypatch.setattr(duel, 'GRADE_RETRY_DELAYS', (.25, .25, .25))
    calls = []
    both_called = threading.Event()

    async def unavailable(answers, *args):
        calls.append(answers[0].answer)
        if len(calls) == 2:
            both_called.set()
        raise QuizError('provider_unavailable', 'temporary', 502)

    game.grade = unavailable
    with game.open():
        play_with_distinct_answers(game)
        assert both_called.wait(2)
        assert game.state(0)['phase'] == 'grading'
        assert game.leave(0).is_success
        time.sleep(.35)
        assert len(calls) == 2 and game.state(1)['phase'] == 'waiting'


def test_duel_uses_same_daily_ai_budget_as_existing_quiz(game):
    game.daily_limit = 2
    with game.open():
        game.prepare()
        game.wait('playing')
        denied = game.client.post('/v1/quizzes', headers={'X-Quiz-Token': 'unused', 'Content-Type': 'application/pdf'},
                                  content=game.material)
        assert denied.status_code == 429 and denied.json()['error']['code'] == 'daily_limit'


def test_gemini_receives_shared_level_in_system_instruction_for_both_documents():
    requests = []
    def capture(request):
        requests.append(json.loads(request.content))
        return httpx.Response(200, json={'candidates': [{'finishReason': 'STOP', 'content': {'parts': [{'text': json.dumps(result())}]}}]})
    async def run():
        async with httpx.AsyncClient(transport=httpx.MockTransport(capture)) as client:
            for pages in (3, 4):
                await generate_quiz(pdf(pages), pages, 'fixture', 'test-model', client, 7)
    asyncio.run(run())
    first, second = requests
    assert first['systemInstruction'] == second['systemInstruction']
    assert '15단계 중 7' in first['systemInstruction']['parts'][0]['text']
    assert first['contents'] != second['contents']


def test_authoritative_timeout_grades_last_draft_and_reveals_only_own_review(game):
    def draft(user, level, choice=-1, text='', seq=None):
        payload = {'round_id': game.round_id, 'level': level, 'choice': choice, 'text': text}
        if seq is not None:
            payload['seq'] = seq
        return game.client.post('/v1/duel/draft', headers=game.tickets[user], json=payload)
    with game.open():
        game.pair()
        assert game.upload(0, start_page=2, end_page=4).is_success
        assert game.upload(1).is_success
        assert game.wait('playing')['review'] == []
        assert draft(0, 1, choice=0, seq=1).json()['question']['level'] == 1
        assert draft(1, 1, choice=0, seq=1).is_success
        assert draft(1, 1, choice=-1, seq=2).is_success  # clear the selection
        assert draft(1, 1, choice=0, seq=1).is_success  # delayed write cannot undo clear
        game.now += 15
        assert draft(0, 1, choice=2).json()['question']['level'] == 2
        assert draft(0, 2, text='정답', seq=2).is_success
        assert draft(0, 2, text='낡은 초안', seq=1).is_success
        assert draft(1, 2, text='다른 참가자의 답').is_success
        game.now += 30
        assert game.state(0)['question']['level'] == 3
        assert draft(0, 3, text='삭제할 답', seq=1).is_success
        assert draft(0, 3, text='', seq=2).is_success
        assert draft(1, 3, text='정답').is_success
        game.state(1)
        game.now += 30
        game.state(0)
        game.state(1)
        game.now += 30
        a = game.wait('results')
        b = game.state(1)
        assert a['results'][0]['score'] == 20 and a['results'][1]['score'] == 15
        assert a['results'] == b['results']
        assert [entry['score'] for entry in a['review']] == [10, 10, 0]
        assert [entry['source_page'] for entry in a['review']] == [2, 3, 4]
        assert [entry['source_page'] for entry in b['review']] == [1, 2, 3]
        assert [entry['answer'] for entry in a['review']] == ['가', '정답', '']
        assert [entry['answer'] for entry in b['review']] == ['', '다른 참가자의 답', '정답']
        assert '다른 참가자의 답' not in json.dumps(a, ensure_ascii=False)
        for entry in a['review']:
            assert 'PDF 3,' in entry['prompt'] and entry['model_answer'] and entry['explanation'] and entry['feedback']
        assert all('PDF 4,' in entry['prompt'] for entry in b['review'])
        game.leave(1)
        assert game.state(0)['review'] == a['review']


def test_both_duel_requests_run_while_other_rooms_can_inspect(game):
    with game.open():
        game.hold_generation.clear()
        game.prepare()
        deadline = time.monotonic() + 2
        while len(game.generated) < 2:
            assert time.monotonic() < deadline
            time.sleep(.01)
        headers = {'X-Quiz-Token': 'unused', 'Content-Type':'application/pdf'}
        assert game.client.post('/v1/pdfs/inspect', headers=headers, content=game.material).is_success
        assert game.state(0)['phase'] == 'generating'  # heartbeat is independent of AI/PDF work
        game.hold_generation.set()
        game.wait('playing')
        assert game.client.post('/v1/pdfs/inspect', headers=headers, content=game.material).is_success


@pytest.mark.parametrize("difficulty,count", [("easy",5),("medium",7),("hard",7),("timeattack",10)])
def test_escape_prepares_whole_set_during_duel(game, monkeypatch, difficulty, count):
    questions = [dict(prompt=f"Q{i}", options=list("ABCD"), correct_index=3,
                      source_page=1, source_quote="source") for i in range(count)]

    async def generate(*args):
        return {"questions": questions}

    monkeypatch.setattr("escape_quiz.generate_sheets", generate)
    with game.open():
        game.hold_generation.clear()
        game.prepare()
        game.wait('generating')
        url = f"/v1/escape/quizzes?difficulty={difficulty}&start_page=2&end_page=3"
        headers = {"Content-Type":"application/pdf"}
        def submit():
            return game.client.post(url, headers=headers, content=game.material)
        try:
            assert not submit().is_success
            headers["Authorization"] = "Bearer " + game.credentials[2]
            response = submit()
            assert response.is_success, response.text
            assert len(response.json()["questions"]) == count
            assert response.json()["questions"][0]["source_page"] == 2
            questions[-1]['options'][0] = 'B'
            assert submit().status_code == 502
            questions.pop()
            assert submit().status_code == 502
        finally:
            game.hold_generation.set()


def test_resending_first_pdf_does_not_repeat_generation_before_peer_uploads(game):
    with game.open():
        game.pair()
        game.hold_generation.clear()
        try:
            assert game.upload(0, start_page=1, end_page=3).is_success
            assert game.first_started.wait(2)
            assert game.upload(0, start_page=1, end_page=3).is_success
            assert game.state(0)['phase'] == 'upload'
            assert game.upload(1).is_success
        finally:
            game.hold_generation.set()
        game.wait('playing')
        assert game.generated == [(3, 7), (4, 7)]


def test_finale_equipment_is_bound_to_seat_and_survives_other_player_leaving(game):
    import base64
    with game.open():
        game.pair()
        invalid = game.client.post('/v1/duel/pdf', params={'round_id': game.round_id}, content=game.material,
                                   headers={**game.tickets[0], 'Content-Type': 'application/pdf', 'X-Quiz-Look': 'invalid'})
        assert invalid.status_code == 422 and game.state(0)['players'][0]['look'] is None
        for slot in (0, 1):
            outfit = dict(type='appearance', body=slot, skin=0, hair=slot, hair_color=0,
                          items=['Shirt', '', '', '', ''], colors=[slot, 0, 0, 0, 0])
            look = dict(version=1, outfit=outfit, rewards=2047, shop_effects=1 << slot)
            headers = {**game.tickets[slot], 'Content-Type': 'application/pdf',
                       'X-Quiz-Look': base64.b64encode(json.dumps(look).encode()).decode()}
            response = game.client.post('/v1/duel/pdf', headers=headers, content=game.material,
                                        params={'round_id':game.round_id})
            assert response.is_success, response.text
        game.wait('playing')
        for level in (1,2,3):
            for slot in (0,1):
                assert game.move(slot, level, choice=0 if level == 1 else -1,
                                 text='' if level == 1 else '정답').is_success
        outcome = game.wait('results')
        assert outcome['results_elapsed_ms'] >= 0
        players = outcome['players']
        assert [(p['slot'],p['look']['outfit']['body'],p['look']['shop_effects']) for p in players] == [(0,0,1),(1,1,2)]
        assert [p['look']['rewards'] for p in players] == [0,127]
        assert game.state(1)['players'] == players
        assert game.leave(0).is_success
        assert game.state(1)['players'] == players


def test_both_duel_uploads_accepted_while_all_ai_slots_are_busy(game):
    from concurrent.futures import ThreadPoolExecutor
    with game.open(), ThreadPoolExecutor(max_workers=6) as pool:
        game.pair()
        game.hold_generation.clear()
        try:
            external = [pool.submit(game.client.post, '/v1/quizzes?target_level=7',
                                    headers={'X-Quiz-Token': 'unused', 'Content-Type': 'application/pdf'},
                                    content=game.material) for _ in range(4)]
            deadline = time.monotonic() + 3
            while len(game.generated) < 4:
                assert time.monotonic() < deadline
                time.sleep(.01)
            # Different page selections must still queue two independent jobs.
            uploads = [pool.submit(game.upload, 0, start_page=1, end_page=3),
                       pool.submit(game.upload, 1)]
            for upload in uploads:
                assert upload.result(timeout=2).is_success
            assert len(game.generated) == 4
            assert game.state(1)['phase'] == 'generating'
        finally:
            game.hold_generation.set()
        assert all(request.result(timeout=3).is_success for request in external)
        assert game.wait('playing')['question'] and len(game.generated) == 6
        assert sorted(game.generated[-2:]) == [(3, 7), (4, 7)]
