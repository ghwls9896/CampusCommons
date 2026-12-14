"""Retry at the game gateway, where each call has to reserve its own free slot."""
import asyncio
import logging
import random
from time import monotonic

from quiz import QuizError

GENERATION_RETRY_DELAYS = (1, 3)
logger = logging.getLogger(__name__)


async def run_request(slots, request, delays, retry_message, *, grading=False):
    # A quick stall can still recover within the existing three-attempt budget.
    # After a long wait don't start a third generation, even on a different error.
    started = monotonic()
    retry_limit = len(delays)
    for attempt in range(len(delays) + 1):
        try:
            async with slots:
                return await request()
        except QuizError as exc:
            if not delays or not 500 <= exc.status < 600:
                raise
            if exc.code not in ('generation_timeout', 'invalid_generation', 'provider_unavailable'):
                raise
            if exc.code == 'invalid_generation' or (grading and exc.code == 'generation_timeout'):
                retry_limit = 1
            if not grading and monotonic() - started >= 30:
                retry_limit = 1
            if attempt >= retry_limit:
                raise QuizError(exc.code, retry_message, exc.status) from exc
            delay = delays[attempt] * random.uniform(0.9, 1.1)
            logger.warning('Quiz retry reason=%s status=%d attempt=%d delay=%.2fs',
                           exc.code, exc.status, attempt+2, delay)
        await asyncio.sleep(delay)
