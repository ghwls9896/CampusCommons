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
    def test_active_window_is_captured_without_selection_after_permission(self):
        pdf = Window('1', 3, 'chrome.exe', 'Chrome', '교재.pdf')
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
        pdf = Window('1', 3, 'com.google.Chrome', 'Chrome', '교재.pdf - Chrome')
        desktop = FakeDesktop(pdf)
        with ScreenStudy(desktop, lambda *_: 'study' if desktop.window == pdf else 'other') as screen:
            screen.enable()
            self.assertEqual(screen.observe(), 'unknown')
            screen.pending.result(2)
            self.assertEqual(screen.observe(), 'study')
            desktop.window = Window('1', 3, 'com.google.Chrome', 'Chrome', '새 탭 - YouTube')
            self.assertEqual(screen.observe(), 'other')
            self.assertIsNone(screen.pending)
            desktop.window = Window('2', 3, 'com.google.Chrome', 'Chrome', '다른 창.pdf')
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
