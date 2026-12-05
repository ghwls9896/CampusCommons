"""Combine a camera observation with evidence from the active monitor in memory."""
from concurrent.futures import ThreadPoolExecutor
from dataclasses import dataclass
from hashlib import sha256
import re
from threading import Lock
import time

REFRESH_SECONDS = 3
MAX_AGE_SECONDS = 8
CURRENT_WINDOW = object()


@dataclass(frozen=True)
class Window:
    id: str
    pid: int
    app: str
    name: str
    title: str
    display: str = ''
    geometry: str = ''

    @property
    def context(self):
        return self.id, self.pid, self.app, self.title, self.display, self.geometry


def combine(scores, screen):
    paper, computer = scores['paper'], scores['screen']
    state = max(scores, key=scores.get)
    engaged = state in ('paper', 'screen')
    if engaged and paper <= .5 and screen == 'unknown':
        return {'observed': False, 'screen': screen}
    result = {'studying': paper, **{name: scores[name] for name in ('phone', 'other', 'away', 'drowsy')}}
    if engaged and paper <= .5:
        # A tentative book guess cannot override visible entertainment.
        result['studying'] = paper + computer if screen == 'study' else 0
        if screen == 'other':
            result['other'] += paper + computer
    else:
        # Exclude the unresolved screen alternative instead of adding its entire
        # weight to whichever camera activity happened to lead.
        total = sum(result.values())
        result = {name: value / total for name, value in result.items()}
    return {'observed': True, 'screen': screen, 'state': max(result, key=result.get), 'probabilities': result}


SENSITIVE_TITLE = re.compile(r'\b(password|sign[ -]?in|log[ -]?in|checkout)\b|비밀번호|로그인|결제', re.I)
SENSITIVE_CONTENT = re.compile(
    r'\b(password|passcode|card number|security code|verification code)\b|비밀번호|카드\s*번호|인증\s*번호', re.I)


class ScreenStudy:
    def __init__(self, desktop, classify_image):
        self.desktop = desktop
        self.classify_image = classify_image
        self.lock = Lock()
        self.worker = ThreadPoolExecutor(max_workers=1, thread_name_prefix='study-window')
        self.enabled = False
        self.reason = "screen_permission"
        self.current = None
        self.revision = 0
        self.sample = None
        self.last_image = None
        self.pending = None
        self.next_capture = 0

    def __enter__(self):
        return self

    def __exit__(self, *_):
        with self.lock:
            self.enabled = False
            self.reset_context(None)
        self.worker.shutdown()

    def enable(self):
        with self.lock:
            self.enabled = True

    def reset_context(self, context):
        if self.pending is not None:
            self.pending.cancel()
            self.pending = None
        self.revision += 1
        self.current = context
        self.sample = None
        self.last_image = None
        self.next_capture = 0

    def active_at_capture(self):
        with self.lock:
            if not self.enabled:
                return None
            window = self.desktop.active()
            key = window.context if window else None
            if key != self.current:
                self.reset_context(key)
            return window

    def observe(self, window=CURRENT_WINDOW):
        current = self.active_at_capture()
        if window is CURRENT_WINDOW:
            window = current
        with self.lock:
            self.reason = 'screen_analyzing'
            if not self.enabled:
                self.reason = 'screen_permission'
                return 'unknown'
            if current is None:
                self.reason = 'screen_no_window' if self.desktop.permitted() else 'screen_permission'
                return 'unknown'
            if window is None or current != window or self.current != window.context:
                return 'unknown'
            if SENSITIVE_TITLE.search(window.title):
                self.reason = 'screen_private'
                return 'unknown'
            now = time.monotonic()
            if self.pending and self.pending.done():
                revision, sampled, result, reason = self.pending.result()
                self.pending = None
                if revision == self.revision:
                    self.sample = sampled, result, reason
            if self.pending is None and now >= self.next_capture:
                self.next_capture = now + REFRESH_SECONDS
                self.pending = self.worker.submit(self.capture, window, self.revision)
            if self.sample and now - self.sample[0] <= MAX_AGE_SECONDS:
                self.reason = self.sample[2]
                return self.sample[1]
            if self.sample:
                self.reason = 'screen_delayed'
            return 'unknown'

    def capture(self, window, revision):
        sampled = time.monotonic()
        def missing(reason):
            return revision, sampled, 'unknown', reason
        try:
            if self.desktop.active() != window:
                return missing('screen_analyzing')
            image, words = self.desktop.capture(window)
            if self.desktop.active() != window:
                return missing('screen_analyzing')
            if SENSITIVE_CONTENT.search(words):
                return missing('screen_private')
            if not image:
                return missing('screen_capture_failed')
            digest = sha256(image).digest()
            with self.lock:
                if revision != self.revision:
                    return missing('screen_analyzing')
                previous = self.last_image
            if previous and previous[0] == digest:
                result = previous[1]
            else:
                try:
                    result = self.classify_image(image, window.title, words)
                except Exception:
                    return missing('screen_model_failed')
            if self.desktop.active() != window:
                return missing('screen_analyzing')
            with self.lock:
                if revision == self.revision:
                    self.last_image = digest, result
            return revision, sampled, result, 'screen_ambiguous' if result == 'unknown' else ''
        except Exception:
            return missing('screen_capture_failed')
