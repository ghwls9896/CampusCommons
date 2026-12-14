"""Combine a camera observation with evidence from the active monitor in memory."""
from concurrent.futures import CancelledError, ThreadPoolExecutor, TimeoutError
from dataclasses import dataclass
from hashlib import sha256
import re
from threading import RLock
import time
import unicodedata

REFRESH_SECONDS = .65
MAX_AGE_SECONDS = 6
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


def attentive_scores(scores, eyes_open):
    # On a laptop webcam the computer itself is typically outside the frame.
    # Resolve only a near tie with generic 'other' when the face is awake.
    if (eyes_open and max(scores, key=scores.get) == 'other' and scores['other'] < .5
            and scores['screen'] >= .3 and scores['other'] - scores['screen'] <= .12
            and scores['screen'] + scores['paper'] >= .42
            and max(scores['phone'], scores['away'], scores['drowsy']) < .12):
        return {**scores, 'screen': scores['screen'] + scores['other'], 'other': 0.}
    return scores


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
        if screen in ('other', 'lobby'):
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


# Match a site title segment, including the suffix desktop browsers add on Windows.
YOUTUBE_TITLE = re.compile(
    r'(?:^|\s[-–—|]\s)(?:\(\d+\)\s*)?(?:youtube|유튜브)'
    r'(?:\s[-–—|]\s(?:google chrome|microsoft(?:\u200b)? edge|mozilla firefox|brave|safari)'
    r'(?:\s[-–—|]\s[^|]+)?)?$', re.I)


_BROWSER = re.compile(r'chrome|chromium|safari|firefox|msedge|edge\.|microsoftedge|brave|arc\.|thebrowser|whale|opera|vivaldi|browser')
_READER = re.compile(r'acrobat|acrobatreader|acrord32|adobe\.reader|pdfexpert|skim-app|foxit|sumatrapdf|pdf(viewer|reader)')
_NON_DOCUMENT = re.compile(r'\.(?:jpe?g|png|heic|tiff?|webp|gif|mp4|mov|svg|bmp)\b|shopping cart|장바구니|game over|구글 검색|google search|검색\s*결과|\bsearch results\b', re.I)
_PAPER_URL = re.compile(r'arxiv\.org/(?:abs|pdf|html)/|openreview\.net/(?:pdf|forum)\?|'
    r'dbpia\.co\.kr/journal/article|pubmed\.ncbi\.nlm\.nih\.gov/\d|sciencedirect\.com/science/article|'
    r'ieeexplore\.ieee\.org/document/\d|link\.springer\.com/article/|acm\.org/doi/|/doi/(?:pdf/)?10\.\d{4,9}/|'
    r'nature\.com/articles/|pmc\.ncbi\.nlm\.nih\.gov/articles/|riss\.kr/link\?id=[at]\d|kci\.go\.kr/.+artiId=', re.I)
_PUBLICATION = re.compile(r'.{5,}\s[-–—|]\s(?:arxiv(?:\.org)?|sciencedirect|springer(?:link| nature link)?|'
    r'scientific reports|nature(?: communications)?|ieee xplore|pubmed|pmc|dbpia|acm digital library)'
    r'(?:$|\s[-–—|])', re.I)


def arxiv_article(words):
    """Recognize a visible URL or HTML-reader controls, not a mention in prose."""
    header = unicodedata.normalize('NFKC', words[:1400]).casefold()
    compact = re.sub(r'\s+', '', header[:650])
    if re.search(r'arx[i1l]v[.,]org/(?:search|list|login|user|help|archive)', compact):
        return False
    if re.search(r'arx[i1l]v[.,]org/(?:htm[l1i]|pdf|abs)/\d{4}[.,]\d{4,5}', compact):
        return True
    # Safari can show only the host. The toolbar is ordered above the article body.
    if re.search(r'(?:^|\n)\s*(?:https?://)?(?:www\.)?arxiv\.org(?:\s|$)', header[:220]):
        return True
    controls = (r'back to abstract|초록으로 돌아가기', r'download pdf|pdf 다운로드',
                r'why html|html을 사용하는 이유', r'report issue|문제 신고',
                r'reading mode|읽기 모드', r'colou?r theme|색상 테마')
    return sum(bool(re.search(p, header)) for p in controls) >= 2


def paper_evidence(title, text):
    """Recognize the body of a research article after the first page scrolls away."""
    title = unicodedata.normalize('NFC', title).casefold()
    text = unicodedata.normalize('NFC', text).casefold()
    if re.search(r'youtube|유튜브|gameplay|뮤직비디오|shopping cart|장바구니|game over', title + '\n' + text):
        return False
    viewer = re.search(r'\.pdf\b|arxiv|dbpia|kci\.go|riss\.kr|논문|학술지|springerlink|ieee xplore|sciencedirect|pubmed', title)
    prose = len(re.findall(r'[a-z가-힣]', text))
    if prose < 30:
        return False
    features = (
        r'\b(?:fig(?:ure)?\.?|tab(?:le)?\.?|eq(?:uation)?\.?|section|appendix)\s*[\d(]|(?:수식|그림|표)\s*[\d(]',
        r'\[\s*\d{1,3}(?:\s*[–,\-]\s*\d{1,3})*\s*\]|\bet al\.?|\([가-힣a-z ,&]+(?:19|20)\d\d[a-z]?\)|\bdoi[.:/ ]|arxiv:',
        r'\b(?:baseline|dataset|validation set|training set|ablation|participants?|sample size|hypothesis)\b|데이터\s*셋|표본|설문\s*조사|가설|실험군|대조군',
        r'\b(?:we (?:show|propose|evaluate|investigate|present|find|demonstrate)|proposed (?:method|model|approach)|this (?:paper|study))\b|본\s*(?:연구|논문)|제안한\s*(?:방법|모델)|선행\s*연구',
        r'\b(?:experiments?|evaluation|methodology|statistically|confidence interval|regression|accuracy|significant|theorem|equation|algorithm)\b|실험|정확도|유의미|상관관계|분석하|분석한|연구\s*결과|분석\s*결과',
        r'\b(?:abstract|introduction|keywords|references|bibliography|conclusion|related work|materials and methods|discussion)\b|초록|서론|관련\s*연구|결론|참고\s*문헌',
    )
    signals = sum(bool(re.search(pattern, text)) for pattern in features)
    return signals >= 3 or (viewer and (signals >= 2 or (signals >= 1 and prose >= 190)))


def visible_document(window, words=''):
    """Use the active reader, PDF tab or visible page controls. Never inspect other tabs."""
    title = unicodedata.normalize('NFC', window.title).strip()
    app = (window.app + ' ' + window.name).casefold()
    if SENSITIVE_TITLE.search(title) or YOUTUBE_TITLE.search(title) or _NON_DOCUMENT.search(title):
        return False
    if SENSITIVE_CONTENT.search(words):
        return False
    pdf = re.search(r'\.pdf(?:$|\s|[-–—|()?#])', title, re.I)
    reader = _READER.search(app) or 'com.apple.preview' in app or '미리보기' in app
    if reader and title:
        return bool(pdf or title.casefold() not in ('미리보기', 'preview', 'home', '홈', 'adobe acrobat', 'adobe acrobat reader'))
    if 'zotero' in app:
        return bool(pdf or re.search(r'.+\s[-–—|]\sZotero$', title, re.I))
    if not _BROWSER.search(app):
        return False
    if pdf or _PAPER_URL.search(title) or _PUBLICATION.search(title) or re.search(r'\[\d{4}\.\d{4,5}(?:v\d+)?\]\s+\S', title):
        return True
    if not words:
        return False
    text = unicodedata.normalize('NFC', words[:4000])
    if _NON_DOCUMENT.search(text):
        return False
    if arxiv_article(text) or _PAPER_URL.search(text[:650]) or paper_evidence(title + ' ' + text[:100], text):
        return True
    toolbar = re.search(r'\b\d{1,4}\s*(?:/|of)\s*\d{1,4}\b.{0,55}?\d{2,3}\s*%', text[:750], re.I)
    return bool(toolbar and (re.search(r'\.pdf\b|figure\s*\d|table\s*\d|abstract|introduction|그림\s*\d|논문|참고문헌|연구', text, re.I)
                            or len(re.findall('[a-zA-Z가-힣]', text)) >= 95))


class ScreenStudy:
    def __init__(self, desktop, classify_image, game_pid=None):
        self.game_pid = game_pid
        self.desktop = desktop
        self.classify_image = classify_image
        self.lock = RLock()
        self.worker = ThreadPoolExecutor(max_workers=1, thread_name_prefix='study-window')
        self.enabled = False
        self.reason = "screen_permission"
        self.current = None
        self.revision = 0
        self.sample = None
        self.last_image = None
        self.pending = None
        self.next_capture = 0
        self.next_permission_check = 0
        self.article_until = 0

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

    def refresh_permission(self, *, force=False):
        """Read OS permission without prompting; discard cached frames on revocation."""
        with self.lock:
            now = time.monotonic()
            if not force and now < self.next_permission_check:
                return self.enabled
            allowed = bool(self.desktop.permitted())
            if not allowed and self.enabled:
                self.reset_context(None)
                self.reason = 'screen_permission'
            self.enabled = allowed
            self.next_permission_check = now + (2 if allowed else .65)
            return allowed

    def reset_context(self, context):
        self.article_until = 0
        if self.pending is not None:
            self.pending.cancel()
            self.pending = None
        self.revision += 1
        self.current = context
        self.sample = None
        self.last_image = None
        self.next_capture = 0

    def suspend(self):
        with self.lock:
            if self.current is not None:
                self.reset_context(None)

    def active_at_capture(self):
        with self.lock:
            if not self.enabled:
                return None
            window = self.desktop.active()
            key = window.context if window and window.pid != self.game_pid else None
            if key != self.current:
                self.reset_context(key)
            return window

    def foreground(self):
        with self.lock:
            return self.active_at_capture(), self.revision

    def preview(self):
        revision, evidence, _ = self.preview_source()
        return revision, evidence

    def preview_source(self):
        with self.lock:
            window = self.active_at_capture()
            evidence = self.observe(window, just_sampled=True) if window and window.pid != self.game_pid else 'unknown'
            return self.revision, evidence, evidence == 'study' and self.reason == 'document'

    def observe(self, window=CURRENT_WINDOW, *, just_sampled=False):
        current = window if just_sampled else self.active_at_capture()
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
            if YOUTUBE_TITLE.search(window.title.strip()):
                self.reason = ''
                return 'other'
            if visible_document(window):
                self.reason = 'document'
                return 'study'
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

    def result_for(self, window, *, with_reason=False):
        # A newly opened window often finishes just after the camera. Allow it
        # to contribute to this frame without holding the model or screen lock.
        with self.lock:
            pending = self.pending if window and window.context == self.current and not self.sample else None
        if pending:
            try:
                pending.result(timeout=.2)
            except (TimeoutError, CancelledError):
                pass
        with self.lock:
            verdict = self.observe(window)
            return (verdict, self.reason) if with_reason else verdict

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
                with self.lock:
                    if revision == self.revision:
                        self.article_until = 0
                return missing('screen_private')
            if not image:
                return missing('screen_capture_failed')
            document = visible_document(window, words)
            with self.lock:
                if revision != self.revision:
                    return missing('screen_analyzing')
                if _NON_DOCUMENT.search(words):
                    self.article_until = 0
                if document and window.title:
                    self.article_until = time.monotonic() + 35
                if document or time.monotonic() < self.article_until:
                    return revision, sampled, 'study', 'document'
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
                if revision == self.revision and result != 'unknown':
                    self.last_image = digest, result
            return revision, sampled, result, 'screen_ambiguous' if result == 'unknown' else ''
        except Exception:
            return missing('screen_capture_failed')
