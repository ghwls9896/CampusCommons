"""Authenticated calls to the project's fixed quiz service endpoints."""
import asyncio
import logging
import os
import time
from contextlib import asynccontextmanager

import httpx

from quiz import AnswerSubmission, QuizError, validate_grades, validate_quiz

logger = logging.getLogger(__name__)


class HostedQuiz:
    ORIGIN = 'https://campuscommons-quiz.onrender.com'

    def __init__(self, access_token: str):
        # Accept only a quiz deployment token, never a Google API key.
        if (not isinstance(access_token, str) or not 1 <= len(access_token) <= 128
                or not access_token.isascii() or not access_token.isprintable()
                or ' ' in access_token or access_token.startswith(('AIza', 'AQ.'))):
            raise ValueError('유효한 퀴즈 서비스 연결 설정이 필요합니다.')
        self._token = access_token

    async def _post(self, client, path, **kwargs):
        # Never follow a redirect carrying the service credential, PDF, or answers.
        try:
            response = await client.post(self.ORIGIN + path, follow_redirects=False,
                                         headers={'X-Quiz-Token': self._token, **kwargs.pop('headers', {})},
                                         **kwargs)
        except httpx.TimeoutException as exc:
            raise QuizError('generation_timeout', '출제 서버 응답 시간이 초과됐습니다.', 504) from exc
        except httpx.NetworkError as exc:
            raise QuizError('provider_unavailable', '출제 서버와 연결이 끊어졌습니다.', 502) from exc
        except httpx.RequestError as exc:
            raise QuizError('quiz_service_unavailable', '퀴즈 서버에 연결하지 못했습니다. 잠시 후 다시 시도해 주세요.', 503) from exc

        if response.is_success:
            try:
                data = response.json()
                if isinstance(data, dict):
                    return data
            except ValueError:
                pass
            raise QuizError('invalid_quiz_response', '퀴즈 서버의 응답을 확인하지 못했습니다.', 502)

        # Error text in remote/proxy responses may contain uploaded/request details.
        # Return only messages belonging to the known student-facing error contract.
        try:
            data = response.json()
            error = data.get('error') if isinstance(data, dict) else None
            code = error.get('code') if isinstance(error, dict) else None
        except ValueError:
            code = None
        if response.status_code == 408 and path == '/v1/quizzes' and code in (None, 'upload_timeout'):
            # The upstream never received the full request. Only the caller's
            # normal retry policy can authorize and reserve another attempt.
            raise QuizError('generation_timeout', '출제 서버 전송 시간이 초과됐습니다.', 504)
        messages = {
            'busy': '퀴즈 서버가 다른 요청을 처리 중입니다. 잠시 후 다시 시도해 주세요.',
            'daily_limit': '오늘 퀴즈 서버의 AI 사용 한도에 도달했습니다.',
            'quota_exceeded': 'Gemini 사용 한도에 도달했습니다. 잠시 후 다시 시도해 주세요.',
            'insufficient_material': '자료가 부족합니다. 학습 내용이 충분한 PDF를 선택해 주세요.',
            'unauthorized': '퀴즈 서버 연결 설정을 확인해 주세요.',
            'provider_payload_too_large': 'AI 요청 용량이 한도를 초과했습니다. 선택한 페이지 범위를 줄여 주세요.',
            'provider_invalid_request': 'AI가 요청 형식을 처리하지 못했습니다. 문제가 반복되면 서버 관리자에게 알려 주세요.',
            'provider_unavailable': 'AI 서비스가 요청을 완료하지 못했습니다. 잠시 후 다시 시도해 주세요.',
            'generation_timeout': 'AI 응답 시간이 초과됐습니다. 잠시 후 다시 시도해 주세요.',
            'invalid_generation': '생성된 문항을 검증하지 못했습니다. 다시 시도해 주세요.',
            'provider_access': '퀴즈 서버의 AI 사용 권한을 확인해 주세요.',
            'provider_region': 'Gemini가 서버의 접속 지역을 허용하지 않습니다. 서버 관리자에게 알려 주세요.',
            'provider_precondition': '서버 관리자가 Gemini 프로젝트의 이용 조건을 확인해야 합니다.',
            'model_unavailable': '퀴즈 서버에 설정된 모델을 사용할 수 없습니다.',
            'server_configuration': '퀴즈 서버의 출제 설정을 확인해 주세요.',
        }
        if response.status_code == 408 and path == '/v1/escape/quizzes' and code in (None, 'upload_timeout'):
            raise QuizError('generation_timeout', '출제 서버 전송 시간이 초과됐습니다.', 504)
        if isinstance(code, str) and code in messages:
            raise QuizError(code, messages[code], response.status_code)
        if code is None and response.status_code in (502, 503, 504):
            raise QuizError('provider_unavailable', messages['provider_unavailable'], response.status_code)
        raise QuizError('quiz_service_unavailable', '퀴즈 서버가 요청을 완료하지 못했습니다. 다시 시도해 주세요.', 502)

    async def generate(self, pdf: bytes, pages: int, client: httpx.AsyncClient, target_level: int | None):
        params = {} if target_level is None else {'target_level': target_level}
        data = await self._post(client, '/v1/quizzes', headers={'Content-Type': 'application/pdf'},
                                content=pdf, params=params, timeout=240)
        page_range = data.get('page_range')
        expected_range = {'start_page': 1, 'end_page': pages, 'total_pages': pages}
        if (page_range != expected_range
                or any(type(page_range[key]) is not int for key in expected_range)):
            raise QuizError('invalid_quiz_response', '퀴즈 서버가 처리한 PDF 범위가 일치하지 않습니다.', 502)
        quiz = validate_quiz({'enough_material': True, 'reason': '', 'questions': data.get('questions')}, pages)
        if 'target_level' in data:
            applied = data['target_level']
            if type(applied) is not int or applied != target_level:
                raise QuizError('invalid_quiz_response', '퀴즈 서버의 적용 난이도를 확인하지 못했습니다.', 502)
            quiz['target_level'] = applied
        return quiz

    async def escape(self, pdf, difficulty, client):
        return await self._post(client, '/v1/escape/quizzes', params={'difficulty': difficulty},
                                headers={'Content-Type': 'application/pdf'}, content=pdf, timeout=240)

    async def grade(self, answers: list[AnswerSubmission], client: httpx.AsyncClient):
        payload = {'answers': [answer.model_dump() for answer in answers]}
        response = await self._post(client, '/v1/quizzes/grade', json=payload, timeout=120)
        return validate_grades(response, answers)


class QuizConnections(httpx.AsyncBaseTransport):
    """Borrow only sockets. Each operation owns its client, headers and cookies."""
    pool = None

    @asynccontextmanager
    async def lifespan(self):
        limits = httpx.Limits(max_connections=8, max_keepalive_connections=8, keepalive_expiry=45)
        async with httpx.AsyncHTTPTransport(limits=limits, retries=0) as transport:
            self.pool = transport
            try:
                yield
            finally:
                self.pool = None

    def client(self):
        # Calls without ASGI startup still own their connections.
        if self.pool is None:
            return httpx.AsyncClient()
        return httpx.AsyncClient(transport=self, follow_redirects=False)

    async def handle_async_request(self, request):
        return await self.pool.handle_async_request(request)

    async def aclose(self):
        # Only the application's lifespan closes the underlying transport.
        pass


class OregonQuiz(HostedQuiz):
    ORIGIN = 'https://campuscommons-quiz-oregon.onrender.com'

    def __init__(self, access_token):
        super().__init__(access_token)
        self.last_wake = float('-inf')
        self.waking = None

    def wake_on_entry(self):
        now = time.monotonic()
        if self.waking and not self.waking.done():
            return
        if now - self.last_wake < 300:
            return
        self.last_wake = now
        self.waking = asyncio.create_task(self._wake())

    async def wait_until_ready(self):
        # Recheck after a long pause in the file picker. A departure must not
        # cancel a cold start shared by both uploads.
        self.wake_on_entry()
        wake = self.waking
        if wake is not None and not await asyncio.shield(wake):
            if self.waking is wake:
                self.last_wake = float('-inf')
            raise QuizError('relay_starting', '출제 서버가 준비 중입니다. 잠시 후 다시 시도해 주세요.', 503)

    async def _wake(self):
        started = time.monotonic()
        ready = False
        try:
            # Only a health check can be queued at the cold proxy. Never park a
            # private request body or reserve Gemini quota while Render spins up.
            async with asyncio.timeout(90), httpx.AsyncClient() as client:
                for delay in (0, 1, 3):
                    if delay:
                        await asyncio.sleep(delay)
                    try:
                        response = await client.get(self.ORIGIN + '/healthz', timeout=80, follow_redirects=False)
                        if response.status_code == 200:
                            health = response.json()
                            if (isinstance(health, dict) and health.get('status') == 'ok'
                                    and isinstance(health.get('quiz'), dict)
                                    and health['quiz'].get('role') == 'generator'):
                                ready = True
                                break
                        elif response.status_code not in (408, 502, 503, 504):
                            break
                    except (httpx.RequestError, ValueError):
                        continue
        except TimeoutError:
            pass
        if not ready or time.monotonic() - started >= 2:
            logger.warning('Quiz relay ready=%s elapsed=%.2fs', ready, time.monotonic() - started)
        return ready

    async def _post(self, client, path, **kwargs):
        # Only a blank, authenticated reservation reaches the durable daily counter.
        token = os.getenv('QUIZ_WORKER_TOKEN', '')
        if not token:
            raise QuizError('server_configuration', '무료 한도 확인 설정을 점검해 주세요.', 503)
        try:
            reserved = await client.post('https://campuscommons-quiz-ai.legendimgod1.workers.dev/reserve',
                                         headers={'Authorization': 'Bearer ' + token},
                                         follow_redirects=False, timeout=10)
        except httpx.RequestError as exc:
            raise QuizError('budget_unavailable', '무료 한도를 확인할 수 없습니다. 잠시 후 다시 시도해 주세요.', 503) from exc
        if reserved.status_code == 429:
            if reserved.headers.get('X-Quiz-Limit') == 'minute':
                raise QuizError('busy', '분당 요청 한도에 도달했습니다. 1분 후 다시 시도해 주세요.', 429)
            raise QuizError('daily_limit', '오늘의 AI 요청 한도에 도달했습니다. 미국 태평양 시간 자정에 초기화됩니다.', 429)
        if reserved.status_code != 204:
            raise QuizError('budget_unavailable', '무료 한도를 확인할 수 없습니다. 관리자에게 알려 주세요.', 503)
        return await super()._post(client, path, **kwargs)
