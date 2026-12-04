"""Render-side adapter for the private CampusCommons Workers AI endpoint."""
import asyncio
import base64
import io
import json
import re
import threading

import httpx

from quiz import (GRADING_PROMPT, Generation, PreciseGradingResult, QuizError,
                  generation_prompt, validate_grades, validate_quiz)


# PDFium is not thread-safe, including when an HTTP request is cancelled.
_pdf_lock = threading.Lock()


def sample_pages(count, limit):
    if count <= limit:
        return list(range(count))
    return [i * (count - 1) // (limit - 1) for i in range(limit)]


def study_pages(pdf, pages):
    import pypdfium2 as pdfium

    selected = sample_pages(pages, 20)
    text_limit = min(5000, 16000 // len(selected))
    parts = []
    used = set()
    with _pdf_lock, pdfium.PdfDocument(pdf) as document:
        if len(document) != pages:
            raise ValueError('page count mismatch')
        texts = {}
        for index in selected:
            page = document[index]
            text_page = page.get_textpage()
            texts[index] = text_page.get_text_range(0, min(text_page.count_chars(), text_limit)).strip()
            text_page.close()
            page.close()

        sparse = [i for i in selected if len(texts[i]) < 100]
        pictures = {sparse[i] for i in sample_pages(len(sparse), 4)}
        for index in selected:
            if not texts[index] and index not in pictures:
                continue
            used.add(index + 1)
            parts.append({'type': 'text', 'text': f'[source_page={index + 1}]\n{texts[index]}'})
            if index in pictures:
                page = document[index]
                bitmap = page.render(scale=1152 / max(page.get_size()))
                output = io.BytesIO()
                bitmap.to_pil().convert('RGB').save(output, 'JPEG', quality=82)
                bitmap.close()
                page.close()
                image = base64.b64encode(output.getvalue()).decode('ascii')
                parts.append({'type': 'image_url', 'image_url': {'url': 'data:image/jpeg;base64,' + image}})
    return parts, used


class CloudflareQuiz:
    def __init__(self, origin: str, token: str):
        self.origin = origin.rstrip('/')
        self.token = token

    async def request(self, client, operation, prompt, content, schema):
        if (not re.fullmatch(r'https://campuscommons-quiz-ai\.[a-z0-9-]+\.workers\.dev', self.origin)
                or not re.fullmatch(r'[A-Za-z0-9_+/=-]{32,128}', self.token)):
            raise QuizError('server_configuration', '퀴즈 서버의 Cloudflare 연결 설정을 확인해 주세요.', 503)
        body = {'messages': [{'role': 'system', 'content': prompt},
                             {'role': 'user', 'content': content}],
                'schema': schema.model_json_schema()}
        try:
            response = await client.post(self.origin + '/' + operation, json=body,
                                         headers={'Authorization': 'Bearer ' + self.token},
                                         follow_redirects=False, timeout=120)
        except httpx.RequestError as exc:
            raise QuizError('provider_unavailable', '출제 서버에 연결하지 못했습니다. 잠시 후 다시 시도해 주세요.', 503) from exc
        if response.status_code == 429:
            if response.headers.get('X-Quiz-Limit') == 'daily':
                raise QuizError('daily_limit', '오늘의 출제·채점 30회를 모두 사용했습니다. 한국 시간 오전 9시에 초기화됩니다.', 429)
            raise QuizError('quota_exceeded', 'Cloudflare AI 사용 한도에 도달했습니다. 잠시 후 또는 한국 시간 오전 9시 이후에 다시 시도해 주세요.', 429)
        if response.status_code in (401, 403):
            raise QuizError('provider_access', '관리자가 출제 서버의 연결 권한을 확인해야 합니다.', 503)
        if response.status_code != 200:
            raise QuizError('provider_unavailable', 'Cloudflare AI 요청을 완료하지 못했습니다. 잠시 후 다시 시도해 주세요.', 503)
        try:
            return response.json()
        except ValueError as exc:
            raise QuizError('invalid_generation', 'AI 응답을 읽을 수 없습니다. 다시 시도해 주세요.', 502) from exc

    async def generate(self, pdf, pages, client, target_level):
        try:
            parts, used = await asyncio.to_thread(study_pages, pdf, pages)
        except Exception as exc:
            raise QuizError('invalid_pdf', '선택한 페이지를 읽지 못했습니다. PDF와 범위를 확인해 주세요.') from exc
        prompt = generation_prompt(target_level) + (
            '\n제공된 발췌문의 [source_page] 번호를 그대로 사용하세요. 서로 다른 페이지를 섞어 인용하지 마세요.')
        payload = await self.request(client, 'generate', prompt, parts, Generation)
        quiz = validate_quiz(payload, pages)
        if any(q['source_page'] not in used for q in quiz['questions']):
            raise QuizError('invalid_generation', '문제의 근거 페이지를 확인할 수 없습니다. 다시 시도해 주세요.', 502)
        if target_level is not None:
            quiz['target_level'] = target_level
        return quiz

    async def grade(self, answers, client):
        content = json.dumps([a.model_dump() for a in answers], ensure_ascii=False)
        payload = await self.request(client, 'grade', GRADING_PROMPT, content, PreciseGradingResult)
        return validate_grades(payload, answers)
