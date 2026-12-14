"""Retry at the game gateway, where each call has to reserve its own free slot."""
import asyncio
import logging
import random

from quiz import QuizError

GENERATION_RETRY_DELAYS = (1, 3)
logger = logging.getLogger(__name__)


async def run_request(slots, request, delays, retry_message):
    # A read timeout or discarded model output may have consumed a full generation.
    # Allow one replacement, not three full waits. Never retry a quota denial.
    remaining = len(delays)
    for attempt in range(len(delays) + 1):
        try:
            async with slots:
                return await request()
        except QuizError as exc:
            if not delays or not 500 <= exc.status < 600:
                raise
            if exc.code in ('generation_timeout', 'invalid_generation'):
                remaining = min(remaining, 1 if attempt == 0 else 0)
            elif exc.code != 'provider_unavailable':
                raise
            if not remaining:
                raise QuizError(exc.code, retry_message, exc.status) from exc
            remaining -= 1
            delay = delays[attempt] * random.uniform(0.9, 1.1)
            logger.warning('Quiz retry reason=%s status=%d attempt=%d delay=%.2fs',
                           exc.code, exc.status, attempt+2, delay)
        await asyncio.sleep(delay)
