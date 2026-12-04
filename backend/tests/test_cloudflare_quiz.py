import asyncio

import httpx
import pytest

from cloudflare_quiz import CloudflareQuiz, sample_pages, study_pages
from quiz import QuizError
from test_quiz import pdf


def test_scanned_pages_keep_original_relative_numbers():
    parts, used = study_pages(pdf(7), 7)
    assert used == {1, 3, 5, 7}
    assert sum(p['type'] == 'image_url' for p in parts) == 4
    assert sample_pages(1000, 20)[-1] == 999


@pytest.mark.parametrize('limit,code', [('daily', 'daily_limit'), ('', 'quota_exceeded')])
def test_limits_never_retry_or_fall_back(limit, code):
    requests = []

    def respond(request):
        requests.append(request)
        return httpx.Response(429, headers={'X-Quiz-Limit': limit})

    async def check():
        provider = CloudflareQuiz('https://campuscommons-quiz-ai.example.workers.dev', 's' * 32)
        async with httpx.AsyncClient(transport=httpx.MockTransport(respond)) as client:
            await provider.generate(pdf(1), 1, client, 1)

    with pytest.raises(QuizError) as failure:
        asyncio.run(check())
    assert failure.value.code == code
    assert len(requests) == 1
    assert requests[0].url.host == 'campuscommons-quiz-ai.example.workers.dev'
