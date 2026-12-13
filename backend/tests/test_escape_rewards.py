import threading
from uuid import UUID

import httpx
import pytest
from fastapi.testclient import TestClient

from app import Settings, create_app
from test_lobby import Accounts
from test_quiz import pdf


@pytest.fixture
def gateway(monkeypatch, tmp_path):
    monkeypatch.setenv('GAME_REWARD_OUTBOX', str(tmp_path / "outbox.sqlite"))
    monkeypatch.setenv('SUPABASE_URL', 'https://accounts.example.test')
    monkeypatch.setenv('SUPABASE_PUBLISHABLE_KEY', 'sb_publishable_test')
    accounts = Accounts()
    owner, stranger = [dict(Authorization='Bearer ' + accounts.issue(i)) for i in (1, 2)]
    grants = []
    paid = threading.Event()

    async def grant(*args):
        grants.append(args)
        paid.set()
        return 6

    async def generate(*args):
        return {'questions': [dict(prompt=f'Q{i}', options=list('ABCD'), correct_index=i % 4,
                                   source_page=1, source_quote='private reasoning') for i in range(10)]}

    monkeypatch.setattr('escape_quiz.generate_sheets', generate)
    monkeypatch.setattr('progression.grant_reward', grant)
    def start():
        return TestClient(create_app(Settings(api_key='test'), lobby_account_transport=httpx.MockTransport(accounts.handle)))
    return start, owner, stranger, grants, paid


@pytest.fixture
def ranked(gateway):
    start, owner, stranger, grants, paid = gateway
    with start() as client:
        response = client.post('/v1/escape/quizzes?difficulty=timeattack&ranked=true',
                               headers={**owner, 'Content-Type': 'application/pdf'}, content=pdf(1))
        response.raise_for_status()
        bundle = response.json()
        keys = [int(q['prompt'][1:]) % 4 for q in bundle['questions']]
        assert all(q['correct_index'] == -1 and 'source_quote' not in q for q in bundle['questions'])
        path = '/v1/escape/rounds/' + bundle['round_id']
        yield client, owner, stranger, path, keys, grants, paid


@pytest.mark.parametrize('mode,count,escapes', [
    ('easy', 5, True), ('medium', 7, True), ('hard', 7, True),
    ('bright', 10, False), ('dark', 10, False)])
def test_ranked_first_answers_and_finish(ranked, mode, count, escapes):
    client, owner, stranger, path, keys, grants, _ = ranked

    def answer(index, choice, **changes):
        return client.post(path + '/answers', headers=owner,
                           json={'mode': mode, 'sheet': index, 'choice': choice, **changes})

    def finish(outcome):
        return client.post(path + '/finish', headers=owner, json={'outcome': outcome})

    assert client.post(path + '/finish', headers=stranger, json={'outcome': 'exit'}).status_code == 404
    assert client.post(path + '/finish', json={'outcome': 'exit'}).status_code == 401
    assert finish('escaped').status_code == 409
    assert answer(0, 0, score=10).status_code == 422
    assert answer(0, (keys[0] + 1) % 4).is_success
    assert answer(0, keys[0]).json() == {'correct_index': keys[0], 'selected': (keys[0] + 1) % 4}
    assert answer(1, keys[1], mode='medium' if mode != 'medium' else 'easy').status_code == 409
    assert answer(2, keys[2]).status_code == 409
    for i in range(1, count):
        assert answer(i, keys[i]).is_success
    if escapes:
        assert answer(count, 0).status_code == 409
    else:
        assert finish('escaped').status_code == 409
        assert answer(0, keys[0]).is_success
    receipt = finish('escaped' if escapes else 'exit').json()
    assert receipt == dict(correct_indices=keys, reward_status='confirmed', account_xp=6)
    assert finish('exit').json() == receipt
    assert answer(0, keys[0]).status_code == 409
    assert grants == [(str(UUID(int=1)), 'escape', path.split('/')[-1], count - 1, mode, escapes)]


@pytest.mark.parametrize('correct', [False, True])
def test_escape_partial_result(ranked, correct):
    client, owner, _, path, keys, grants, _ = ranked
    assert client.post(path + '/answers', headers=owner,
                       json={'mode': 'hard', 'sheet': 0, 'choice': (keys[0] + int(not correct)) % 4}).is_success
    result = client.post(path + '/finish', headers=owner, json={'outcome': 'exit'}).json()
    assert result['account_xp'] == (6 if correct else 0)
    assert len(grants) == int(correct)
    if correct:
        assert grants[0][3:] == (1, 'hard', False)


def test_abandoned_round_grants_first_correct_once(ranked, monkeypatch):
    client, owner, _, path, keys, grants, paid = ranked
    monkeypatch.setattr('escape_quiz.ROUND_IDLE_SECONDS', .15)
    assert client.post(path + '/answers', headers=owner,
                       json={'mode': 'easy', 'sheet': 0, 'choice': keys[0]}).is_success
    assert paid.wait(timeout=2)
    assert client.post(path + '/finish', headers=owner, json={'outcome': 'exit'}).is_success
    assert len(grants) == 1 and grants[0][3:] == (1, 'easy', False)


def test_ranked_progress_and_receipt_survive_worker_restart(gateway):
    start, owner, _, grants, _ = gateway
    with start() as client:
        bundle = client.post('/v1/escape/quizzes?difficulty=timeattack&ranked=true',
                             headers={**owner, 'Content-Type': 'application/pdf'}, content=pdf(1)).json()
        path = '/v1/escape/rounds/' + bundle['round_id']
        key = int(bundle['questions'][0]['prompt'][1:]) % 4
        choice = dict(mode='medium', sheet=0, choice=key)
        assert client.post(path + '/answers', headers=owner, json=choice).is_success
    with start() as client:
        replay = client.post(path + '/answers', headers=owner, json={**choice, 'choice': (key + 1) % 4})
        assert replay.json() == dict(correct_index=key, selected=key)
        receipt = client.post(path + '/finish', headers=owner, json={'outcome': 'exit'}).json()
        assert receipt['account_xp'] == 6
    with start() as client:
        assert client.post(path + '/finish', headers=owner, json={'outcome': 'exit'}).json() == receipt
        assert client.post(path + '/answers', headers=owner, json=choice).status_code == 409
    assert len(grants) == 1 and grants[0][3:] == (1, 'medium', False)
