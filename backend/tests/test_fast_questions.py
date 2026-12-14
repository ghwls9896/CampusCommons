"""Synthetic classroom material only. Exercise the provider boundary and real room state machines."""
import asyncio
import json
import threading
from concurrent.futures import ThreadPoolExecutor

import httpx
import pytest

from app import Settings
from escape_quiz import generate_sheets, validate_sheets
from quiz import QuizError, generate_quiz
from test_duel import Game
from test_generation_latency import Relay, local_game, submit
from test_quiz import pdf


def ask(items, *, escape=False):
    async def run():
        def provider(req):
            contract = json.loads(req.content)['generationConfig']['responseFormat']['text']['schema']
            assert 'items' in contract['properties']
            return httpx.Response(200, json={'candidates': [{'finishReason': 'STOP',
                'content': {'parts': [{'text': json.dumps({'items': items})}]}}]})
        async with httpx.AsyncClient(transport=httpx.MockTransport(provider)) as client:
            if escape:
                payload = await generate_sheets(pdf(), 3, 'easy', Settings(api_key='fixture'), client)
                return validate_sheets(payload, 'easy', 3)
            return (await generate_quiz(pdf(), 3, 'fixture', Settings().model, client, 7))['questions']
    return asyncio.run(run())


def material():
    return [
        dict(q='스택의 순서는?', a=['LIFO', 'FIFO', '랜덤', '정렬'], page=1, quote='LIFO', why='마지막 항목이 먼저 나간다.', rubric=[]),
        dict(q='먼저 넣은 값을 먼저 꺼내는 구조는?', a=['큐'], page=2, quote='queue', why='선입선출이다.',
             rubric=[dict(description='큐를 식별', max_points=10)]),
        dict(q='스택과 큐의 차이는?', a=['스택은 후입선출, 큐는 선입선출이다.'], page=3, quote='order', why='인출 순서가 다르다.',
             rubric=[dict(description='스택', max_points=4), dict(description='큐', max_points=6)])]


def test_compact_quiz_preserves_keys_rubrics_and_source_pages():
    a, b, c = ask(material())
    assert [i['answer_type'] for i in (a, b, c)] == ['multiple_choice', 'short_answer', 'written']
    assert a['options'][a['correct_index']] == a['model_answer'] == 'LIFO'
    assert b['options'] == [] and b['correct_index'] == -1 and b['model_answer'] == '큐'
    assert [r['max_points'] for r in c['grading_criteria']] == [4, 6]
    assert [i['source_page'] for i in (a, b, c)] == [1, 2, 3]


def test_compact_escape_keeps_the_correct_choice_when_permuted():
    items = [dict(q=f'문항 {n}', a=[str(n), 'x', 'y', 'z'], page=2, quote='source') for n in range(5)]
    for n, q in enumerate(ask(items, escape=True)):
        assert len(q['options']) == 4 and q['options'][q['correct_index']] == str(n)
        assert q['source_quote'] == 'source' and q['source_page'] == 2
    items[2]['a'][0] = 'x'
    with pytest.raises(QuizError) as error:
        ask(items, escape=True)
    assert error.value.code == 'invalid_generation'


@pytest.mark.parametrize('bad', [dict(a=['한 개']), dict(page=4), dict(quote=' '), dict(a=['가','가','나','다'])])
def test_bad_compact_output_never_bypasses_validation(bad):
    items = material()
    items[0].update(bad)
    with pytest.raises(QuizError) as error:
        ask(items)
    assert error.value.code == 'invalid_generation'


def finish(game, user, text):
    assert game.move(user, 1, choice=0).is_success
    assert game.move(user, 2, text=text).is_success
    assert game.move(user, 3, text=text).is_success


def test_finished_player_is_graded_while_peer_plays_without_revealing_results(monkeypatch):
    game = Game(monkeypatch)
    called = threading.Event()
    original = game.grade
    async def grade(*args):
        result = await original(*args)
        called.set()
        return result
    game.grade = grade
    with game.open():
        game.prepare()
        game.wait('playing')
        finish(game, 0, '먼저 제출한 답')
        assert called.wait(1)
        for user in (0, 1):
            state = game.state(user)
            assert not state['review'] and not state['results']
        assert game.state(1)['phase'] == 'playing'
        finish(game, 1, '정답')
        assert len(game.wait('results')['results']) == 2
        assert len(game.graded) == 2


def test_exact_answers_need_no_ai_budget_even_when_all_slots_spent(monkeypatch):
    game = Game(monkeypatch)
    game.daily_limit = 2
    with game.open():
        game.prepare()
        game.wait('playing')
        for user in (0, 1):
            finish(game, user, '자료의 핵심 개념')
        assert [r['score'] for r in game.wait('results')['results']] == [30, 30]
        assert not game.graded


def test_abandoned_early_grading_is_cancelled(monkeypatch):
    game = Game(monkeypatch)
    started, cancelled = threading.Event(), threading.Event()
    async def grading(*args):
        started.set()
        try:
            await asyncio.Event().wait()
        finally:
            cancelled.set()
    game.grade = grading
    with game.open():
        game.prepare()
        game.wait('playing')
        finish(game, 0, '나중에 취소될 답안')
        assert started.wait(1)
        assert game.leave(1).is_success and cancelled.wait(1)
        assert game.state(0)['phase'] == 'waiting'


def test_escape_waits_out_cold_start_before_reservation_and_recovers_upload_timeout(monkeypatch):
    relay = Relay([(408, 'upload_timeout')])
    event, release = threading.Event(), threading.Event()
    async def wake():
        event.set()
        while not release.is_set():
            await asyncio.sleep(.01)
        return True
    def begin():
        if not relay.waking:
            relay.waking = asyncio.create_task(wake())
    relay.wake_on_entry = begin
    game = local_game(monkeypatch, relay)
    with game.client, ThreadPoolExecutor(1) as pool:
        request = pool.submit(submit, game)
        try:
            assert event.wait(1)
            assert relay.paths == []
        finally:
            release.set()
        assert request.result(timeout=4).is_success
        assert relay.paths == ['/reserve', '/v1/escape/quizzes'] * 2


def test_keep_alive_transport_scoped_to_service_without_shared_cookies(monkeypatch):
    from app import create_app
    from fastapi.testclient import TestClient
    from test_quiz import result
    from quiz import validate_quiz
    opened, closed, calls = [], [], []

    class Transport(httpx.AsyncBaseTransport):
        def __init__(self, **kwargs):
            opened.append(self)

        async def handle_async_request(self, request):
            calls.append((self, request.headers.get('cookie')))
            return httpx.Response(200, headers={'set-cookie': 'session=isolated; Path=/'})

        async def aclose(self):
            closed.append(self)

    async def generator(doc, pages, key, model, client):
        response = await client.get("https://mock.example.test/document")
        assert response.is_success
        return validate_quiz(result(), pages)

    monkeypatch.setattr(httpx, 'AsyncHTTPTransport', Transport)
    app = create_app(Settings(api_key='fixture', access_token='test'), generator)
    with TestClient(app) as client:
        for _ in range(2):
            assert client.post('/v1/quizzes', content=pdf(), headers={
                'X-Quiz-Token': 'test', 'Content-Type': 'application/pdf'}).is_success
            assert not closed
    assert len(opened) == 1 and closed == opened
    assert calls == [(opened[0], None)] * 2


@pytest.mark.parametrize("escape", [False, True])
def test_output_language_is_explicit_in_final_instruction(escape):
    async def run():
        def provider(req):
            final = json.loads(req.content)['contents'][0]['parts'][-1]['text']
            assert '한국어' in final and '보기' in final and '자료' in final
            return httpx.Response(200, json={'candidates': [{'finishReason': 'STOP',
                'content': {'parts': [{'text': json.dumps({'items': []})}]}}]})
        async with httpx.AsyncClient(transport=httpx.MockTransport(provider)) as client:
            if escape:
                assert await generate_sheets(pdf(), 3, 'easy', Settings(api_key='fixture'), client) == {'questions': []}
            else:
                with pytest.raises(QuizError, match='세 단계'):
                    await generate_quiz(pdf(), 3, 'fixture', Settings().model, client, 7)
    asyncio.run(run())
