from io import BytesIO
from pathlib import Path
import sys
import threading
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from screen_study import Window, ScreenStudy, combine


def scores(paper=0, screen=0, phone=0, other=0, away=0, drowsy=0):
    return dict(paper=paper, screen=screen, phone=phone, other=other, away=away, drowsy=drowsy)


class FakeDesktop:
    def __init__(self, window):
        self.window = window
        self.captured = []

    def windows(self):
        return [self.window]

    def active(self):
        return self.window

    def capture(self, window):
        self.captured.append(window)
        return b'fixture screenshot', ''


class ScreenStudyTests(unittest.TestCase):
    def test_document_reader_and_browser_pdf_bypass_visual_inference_and_reset_per_tab(self):
        desktop = FakeDesktop(None)
        with ScreenStudy(desktop, lambda *_: 'other') as screen:
            screen.enable()
            for app, title in [('com.apple.Preview', '학회자료.pdf (12/19)'), ('com.apple.Preview', 'Study of Mathematics — 3페이지 중 2페이지'),
                               ('com.google.Chrome', 'notes.pdf - Google Chrome'), ('com.apple.Safari', '2301.00001.pdf'),
                               ('com.adobe.Reader', 'Learning – Adobe Acrobat Reader'), ('chrome.exe', '학습 자료.pdf - Chrome')]:
                desktop.window = Window('7', 43, app, 'Reader', title)
                self.assertEqual(screen.preview()[1], 'study', title)
            desktop.window = Window('7', 43, 'com.google.Chrome', 'Chrome', '회고.pdf - YouTube')
            self.assertEqual(screen.preview()[1], 'other')
            desktop.window = Window('7', 43, 'com.google.Chrome', 'Chrome', '로그인 - 제목.pdf')
            self.assertEqual(screen.preview()[1], 'unknown')
            self.assertFalse(desktop.captured)

    def test_document_body_with_hidden_file_name_uses_visible_toolbar_and_content(self):
        from screen_study import visible_document
        window = Window('1', 12, 'com.google.Chrome', 'Chrome', 'Attention Is All You Need')
        self.assertTrue(visible_document(window, 'arxiv.org/pdf/1706.03762 6 / 15 100% Model Architecture'))
        self.assertTrue(visible_document(window, '5 / 18 125% Figure 2. Input representations are trained jointly.'))
        self.assertFalse(visible_document(window, 'shopping cart 5 / 18 125%'))
        self.assertFalse(visible_document(window, 'chat about a paper and an attached document.pdf'))

    def test_arxiv_html_in_browser_recognizes_url_and_header_without_a_pdf(self):
        from screen_study import visible_document
        for app in ('com.google.Chrome', 'com.apple.Safari', 'company.thebrowser.Browser'):
            tab = Window('2', 33, app, 'Browser', 'The Llama 3 Herd of Models')
            for words in ('https://arxiv.org/html/2407.21783v3#S4 4.1 Architecture',
                          'arXiv . org / htmI / 2407.21783v3  3.1 Training',
                          'arxiv.org    7. Discussion', 'Back to Abstract Download PDF Contents',
                          'Why HTML? Report Issue Reading mode Colour theme',
                          '초록으로 돌아가기 PDF 다운로드 목차 읽기 모드'):
                with self.subTest(app=app, words=words):
                    self.assertTrue(visible_document(tab, words))
            for words in ('arxiv.org/search/?query=biology', 'Chat: I read a paper on arXiv',
                          'Sign in Enter your password arxiv.org/html/2407.21783v3'):
                self.assertFalse(visible_document(tab, words))

    def test_arxiv_html_stays_study_when_scrolling_until_a_real_tab_change(self):
        from unittest.mock import Mock
        desktop = FakeDesktop(Window('89', 3, 'com.apple.Safari', 'Safari', 'Synthetic article'))
        desktop.capture = Mock(side_effect=[(b'header','arxiv.org/html/2412.12345v1'),
            (b'figure','2.5'), (b'other','Watch a movie')])
        with ScreenStudy(desktop, lambda *_: 'other') as screen:
            screen.enable()
            for title,expected in [('Synthetic article','study'),('Synthetic article','study'),('Movie','other')]:
                desktop.window = Window('89', 3, 'com.apple.Safari', 'Safari', title)
                screen.next_capture = 0
                screen.observe()
                screen.pending.result(2)
                self.assertEqual(screen.observe(), expected)

    def test_html_papers_win_over_generic_other_and_do_not_carry_across_tabs(self):
        from unittest.mock import Mock
        from screen_study import visible_document
        desktop = FakeDesktop(None)
        classify = Mock(return_value='other')
        pages = [
            ('Effects on memory | Scientific Reports', 'nature.com/articles/s41598-024-001 Table 2'),
            ('Transformer training', 'arxiv.org/html/2311.10101v2 4. Experiments Here we describe the ablation.'),
            ('', 'DBpia 학술저널 연구 결과는 다음과 같다. 본 연구는 학습 동기를 분석하였다.'),
            ('Research on attention', 'As shown in Figure 3, we evaluate the proposed method on the test dataset [14].'),
            ('사회적 학습에 관한 연구', '설문조사에 응답한 표본을 분석하였다. 선행연구에 따르면 그림 2에 나타난 효과는 통계적으로 유의미하다.'),
            ('Graph regularization - ScienceDirect', ''),
            ('Effects in experiments - PMC', ''),
            ('연구 자료', 'riss.kr/link?id=A202321 Knowledge transfer in university classes'),
        ]
        with ScreenStudy(desktop, classify) as screen:
            screen.enable()
            for title, words in pages:
                with self.subTest(title=title):
                    desktop.window = Window('42', 30, 'com.google.Chrome', 'Chrome', title)
                    desktop.capture = lambda w: (b'article', words)
                    state = screen.observe()
                    if state == 'unknown':
                        screen.pending.result(2)
                        state = screen.observe()
                    self.assertEqual(state, 'study')
                    self.assertEqual(screen.reason, 'document')
            desktop.window = Window('42', 30, 'com.google.Chrome', 'Chrome', '게임 영상 - YouTube')
            self.assertEqual(screen.preview()[1], 'other')
            self.assertNotEqual(screen.reason, 'document')
        classify.assert_not_called()
        for title in ['로그인 - DBpia', '검색결과 - RISS', 'Search results | Nature', 'Nature and hiking - YouTube']:
            self.assertFalse(visible_document(Window('2', 3, 'com.apple.Safari', 'Safari', title), 'Abstract references Figure 1. This paper uses a dataset.'))

    def test_active_window_is_captured_without_selection_after_permission(self):
        pdf = Window('1', 3, 'chrome.exe', 'Chrome', 'Course materials')
        desktop = FakeDesktop(pdf)
        with ScreenStudy(desktop, lambda *_: 'other') as screen:
            self.assertEqual(screen.observe(), 'unknown')
            self.assertEqual(desktop.captured, [])
            screen.enable()
            self.assertEqual(screen.observe(), 'unknown')
            screen.pending.result(2)
            self.assertEqual(screen.observe(), 'other')
        self.assertEqual(desktop.captured, [pdf])

    def test_capture_failure_and_model_ambiguity_report_different_reasons(self):
        desk = FakeDesktop(Window('1', 9, 'Chrome', 'Chrome', 'Lecture'))
        for jpeg, reason in [(b'', 'screen_capture_failed'), (b'fixture', 'screen_ambiguous')]:
            desk.capture = lambda _, data=jpeg: (data, '')
            with self.subTest(reason=reason), ScreenStudy(desk, lambda *_: 'unknown') as screen:
                screen.enable()
                screen.observe()
                self.assertEqual(screen.reason, 'screen_analyzing')
                screen.pending.result(2)
                self.assertEqual(screen.observe(), 'unknown')
                self.assertEqual(screen.reason, reason)

    def test_sensitive_title_is_not_captured(self):
        desktop = FakeDesktop(Window('1', 3, 'chrome.exe', 'Chrome', '결제 - 강의'))
        with ScreenStudy(desktop, lambda *_: 'study') as screen:
            screen.enable()
            self.assertEqual(screen.observe(), 'unknown')
        self.assertEqual(desktop.captured, [])

    def test_tab_change_during_webcam_inference_invalidates_snapshot(self):
        desktop = FakeDesktop(Window('1', 3, 'chrome.exe', 'Chrome', 'Video A'))
        with ScreenStudy(desktop, lambda *_: 'study') as screen:
            screen.enable()
            self.assertEqual(screen.observe(), 'unknown')
            screen.pending.result(2)
            self.assertEqual(screen.observe(), 'study')
            snapshot = screen.active_at_capture()
            desktop.window = Window('1', 3, 'chrome.exe', 'Chrome', 'Video B')
            self.assertEqual(screen.observe(snapshot), 'unknown')

    def test_flat_camera_frame_has_no_study_evidence(self):
        try:
            from PIL import Image
        except ImportError:
            self.skipTest('Pillow is in the QEV runtime')
        from qev_backend import QEVBackend

        backend = QEVBackend.__new__(QEVBackend)
        backend.mode, backend.device = 'fast', 'fixture'
        with Image.new('RGB', (256, 144), 'white') as image, BytesIO() as input_bytes:
            image.save(input_bytes, format='JPEG')
            result = backend.classify_pose(input_bytes.getvalue())
        self.assertFalse(result['observed'])
        self.assertNotIn('probabilities', result)

    def test_scrolled_paper_needs_no_abstract_or_pdf_filename(self):
        from qev_backend import QEVBackend
        from PIL import Image, ImageDraw
        from unittest.mock import Mock
        backend = QEVBackend.__new__(QEVBackend)
        backend.classify_with = Mock(return_value=dict(state='other', confidence=.93))
        with Image.new('RGB', (950, 620), 'white') as image, BytesIO() as buffer:
            draw = ImageDraw.Draw(image)
            for y in range(45, 580, 20):
                draw.text((100, y), 'The model was evaluated on a separate dataset using the proposed method.', fill='black')
            image.save(buffer, format='JPEG')
            for title, words in [
                ('학회자료.pdf (8/19)', '그림 3은 실험에 사용한 데이터셋을 보여준다. 제안한 방법의 성능을 기존 방법과 비교하였다. 표 2에서 결과를 확인할 수 있다.'),
                ('Learning representations — Safari', 'As shown in Figure 4, the proposed method improves accuracy on the test dataset compared with the baseline [15].'),
                ('2403.12345.pdf', 'We evaluate the model on the validation set. Each experiment is repeated with several independent samples. Table 3 lists the estimates.'),
                ('논문 보기 | DBpia', '본 연구에서는 선행연구를 바탕으로 가설을 설정하였다. 설문조사를 실시하고 표본을 분석하였다.'),
            ]:
                with self.subTest(title=title):
                    self.assertEqual(backend.classify_screen(buffer.getvalue(), title=title, words=words), 'study')
            for title, text in [('자료.pdf', 'New game achievements'), ('게임방', 'Figure 1'), ('논문.pdf', '')]:
                self.assertEqual(backend.classify_screen(buffer.getvalue(), title=title, words=text), 'other')

    def test_blank_or_protected_screen_is_unknown(self):
        try:
            from PIL import Image
        except ImportError:
            self.skipTest('Pillow is in the QEV runtime')
        from qev_backend import QEVBackend

        backend = QEVBackend.__new__(QEVBackend)
        backend.mode, backend.device = 'fast', 'fixture'
        with Image.new('RGB', (512, 288), 'black') as image, BytesIO() as buffer:
            image.save(buffer, format='JPEG')
            self.assertEqual(backend.classify_screen(buffer.getvalue()), 'unknown')

    def test_covered_camera_with_a_bright_timestamp_is_unreadable(self):
        from PIL import Image, ImageDraw, ImageFont
        from qev_backend import QEVBackend
        backend = QEVBackend.__new__(QEVBackend)
        backend.mode, backend.device = 'fast', 'fixture'
        with Image.new('RGB', (512, 288), (3, 3, 3)) as image, BytesIO() as buffer:
            ImageDraw.Draw(image).text((8, 8), '12:30:01', fill='white', font=ImageFont.load_default(size=32))
            image.save(buffer, format='JPEG')
            self.assertFalse(backend.classify_pose(buffer.getvalue())['observed'])

    def test_screen_requires_study_context_and_uncertain_stops_observation(self):
        pose = scores(paper=.08, screen=.82, other=.10)
        self.assertEqual(combine(pose, 'study')['state'], 'studying')
        self.assertEqual(combine(pose, 'other')['state'], 'other')
        self.assertFalse(combine(pose, 'unknown')['observed'])

    def test_active_paper_resolves_uncertain_desk_pose_only_with_screen_attention(self):
        from screen_study import attentive_scores
        weak = scores(screen=.37, paper=.09, other=.40, drowsy=.07, phone=.04, away=.03)
        self.assertEqual(combine(attentive_scores(weak, True), 'study')['state'], 'studying')
        self.assertEqual(combine(attentive_scores(weak, False), 'study')['state'], 'other')
        self.assertEqual(combine(attentive_scores(weak, True), 'other')['state'], 'other')
        for state in ('phone', 'away', 'drowsy', 'other'):
            clear = scores(screen=.25, **{state:.75})
            self.assertEqual(combine(attentive_scores(clear, True), 'study')['state'], state)

    def test_paper_and_nonstudy_are_not_overridden_by_the_screen(self):
        self.assertEqual(combine(scores(paper=.88, screen=.12), 'other')['state'], 'studying')
        for state in ('phone', 'away', 'drowsy', 'other'):
            pose = scores(paper=.29, screen=.30, **{state: .41})
            self.assertEqual(combine(pose, 'study')['state'], state)

    def test_small_chat_foreground_does_not_decide_the_whole_monitor(self):
        chat = Window('1', 3, 'com.discord.Discord', 'Discord', 'Chat')
        desktop = FakeDesktop(chat)
        with ScreenStudy(desktop, lambda *_: 'unknown') as screen:
            screen.enable()
            self.assertEqual(screen.observe(), 'unknown')
            screen.pending.result(2)
            self.assertEqual(screen.observe(), 'unknown')
        self.assertEqual(desktop.captured, [chat])

    def test_moving_same_window_to_another_monitor_invalidates_study(self):
        from dataclasses import replace
        pdf = Window('1', 3, 'chrome.exe', 'Chrome', 'Lecture', display='display-A')
        desktop = FakeDesktop(pdf)
        with ScreenStudy(desktop, lambda *_: 'study') as screen:
            screen.enable()
            screen.observe()
            screen.pending.result(2)
            self.assertEqual(screen.observe(), 'study')
            desktop.window = replace(pdf, display='display-B')
            self.assertEqual(screen.observe(pdf), 'unknown')
            self.assertEqual(screen.observe(), 'unknown')

    def test_windows_clips_active_window_and_masks_occlusion(self):
        from contextlib import nullcontext
        from types import SimpleNamespace
        from unittest.mock import Mock
        from desktop_capture import WindowsDesktop
        from PIL import Image

        desktop = WindowsDesktop.__new__(WindowsDesktop)
        bounds = (-1600, -120, 0, 780)
        rect = (-1700, 0, -1200, 200)
        desktop.window_rect = lambda _: rect
        desktop.covers = lambda _: [(-1600, 0, -1500, 100)]
        window = Window('10', 20, 'test.exe', 'fixture', 'Small window', str((3, bounds)), str(rect))
        desktop.active = lambda: window
        desktop.monitor_bounds = lambda *_: (3, bounds)
        capture = Mock()
        capture.grab.return_value = SimpleNamespace(size=(400, 200), bgra=b'\xff' * (400 * 200 * 4))
        desktop.grabber = lambda: nullcontext(capture)
        jpeg, _ = desktop.capture(window)
        capture.grab.assert_called_once_with((-1600, 0, -1200, 200))
        with Image.open(BytesIO(jpeg)) as image:
            self.assertEqual(image.size, (400, 200))
            self.assertEqual(image.getpixel((50, 50)), (0, 0, 0))
            self.assertEqual(image.getpixel((200, 50)), (255, 255, 255))

    def test_uncertain_book_does_not_override_visible_entertainment(self):
        result = combine(scores(paper=.46, screen=.31, other=.1, phone=.13), 'other')
        self.assertEqual(result['state'], 'other')
        self.assertEqual(result['probabilities']['studying'], 0)

    def test_computer_score_does_not_instantly_confirm_ambiguous_phone(self):
        result = combine(scores(phone=.39, screen=.38, other=.23), 'study')
        self.assertEqual(result['state'], 'phone')
        self.assertLess(result['probabilities']['phone'], .75)

    def test_ambiguous_paper_pose_does_not_invent_a_nonstudy_interval(self):
        self.assertFalse(combine(scores(paper=.45, screen=.4, other=.15), 'unknown')['observed'])

    def test_login_navigation_is_distinct_from_a_password_form(self):
        pdf = Window('1', 3, 'chrome.exe', 'Chrome', 'Calculus')
        for words, expected in [('Sign in   Calculus lecture limits', 'study'),
                                ('Email address   Enter your password', 'unknown')]:
            desktop = FakeDesktop(pdf)
            desktop.capture = lambda _, words=words: (b'fixture', words)
            with self.subTest(words=words), ScreenStudy(desktop, lambda *_: 'study') as screen:
                screen.enable()
                screen.observe()
                screen.pending.result(2)
                self.assertEqual(screen.observe(), expected)

    def test_youtube_preview_uses_site_segment_and_respects_privacy(self):
        from screen_study import YOUTUBE_TITLE
        for title in ('YouTube', '(13) YouTube', 'Lecture - YouTube - Google Chrome', '영상 – 유튜브'):
            self.assertIsNotNone(YOUTUBE_TITLE.search(title))
        for title in ('YouTube statistics.pdf', 'YouTube - Google Search', 'How to study on YouTube'):
            self.assertIsNone(YOUTUBE_TITLE.search(title))
        desktop = FakeDesktop(Window('1', 3, 'chrome.exe', 'Chrome', '로그인 - YouTube'))
        with ScreenStudy(desktop, lambda *_: 'other') as screen:
            self.assertEqual(screen.preview()[1], 'unknown')
            screen.enable()
            self.assertEqual(screen.preview()[1], 'unknown')
            self.assertEqual(desktop.captured, [])

    def test_same_window_tab_change_discards_old_decision(self):
        pdf = Window('1', 3, 'com.google.Chrome', 'Chrome', 'Lecture - Chrome')
        desktop = FakeDesktop(pdf)
        with ScreenStudy(desktop, lambda *_: 'study' if desktop.window == pdf else 'other') as screen:
            screen.enable()
            self.assertEqual(screen.observe(), 'unknown')
            screen.pending.result(2)
            self.assertEqual(screen.observe(), 'study')
            desktop.window = Window('1', 3, 'com.google.Chrome', 'Chrome', '새 탭 - YouTube')
            self.assertEqual(screen.observe(), 'other')
            self.assertIsNone(screen.pending)
            desktop.window = Window('2', 3, 'com.google.Chrome', 'Chrome', '다른 창')
            self.assertEqual(screen.observe(), 'unknown')
            screen.pending.result(2)
            self.assertEqual(screen.observe(), 'other')
        self.assertEqual(desktop.captured[-1].id, '2')

    def test_late_capture_cannot_restore_study_after_tab_switch(self):
        desktop = FakeDesktop(Window('1', 3, 'chrome.exe', 'Chrome', 'Video A'))
        started = threading.Event()
        finish = threading.Event()

        def classify(_, title, words):
            if title == 'Video B':
                return 'other'
            started.set()
            finish.wait(2)
            return 'study'

        with ScreenStudy(desktop, classify) as screen:
            screen.enable()
            self.assertEqual(screen.observe(), 'unknown')
            self.assertTrue(started.wait(2))
            desktop.window = Window('1', 3, 'chrome.exe', 'Chrome', 'Video B')
            self.assertEqual(screen.observe(), 'unknown')
            finish.set()
            screen.pending.result(2)
            self.assertEqual(screen.observe(), 'other')

    def test_unchanged_monitor_is_recaptured_without_repeating_inference(self):
        from unittest.mock import Mock
        desktop = FakeDesktop(Window('1', 3, 'pdf', 'PDF', 'Lecture'))
        classify = Mock(return_value='study')
        with ScreenStudy(desktop, classify) as screen:
            screen.enable()
            screen.observe()
            screen.pending.result(2)
            screen.next_capture = 0
            screen.observe()
            screen.pending.result(2)
            self.assertEqual(screen.observe(), 'study')
        self.assertEqual(len(desktop.captured), 2)
        classify.assert_called_once()


if __name__ == '__main__':
    unittest.main()
