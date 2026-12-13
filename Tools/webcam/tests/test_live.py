"""Real loopback HTTP tests; no camera or external network is used."""
from contextlib import contextmanager
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
from pathlib import Path
import sys
import threading
import unittest
from urllib.error import HTTPError
from urllib.request import Request, urlopen

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import probe
import live
from screen_study import Window


@contextmanager
def running(handler):
    server = ThreadingHTTPServer(('127.0.0.1', 0), handler)
    thread = threading.Thread(target=server.serve_forever, kwargs={'poll_interval': .01}, daemon=True)
    thread.start()
    try:
        yield server, f'http://127.0.0.1:{server.server_port}'
    finally:
        server.shutdown()
        server.server_close()
        thread.join()


class ModelReply(BaseHTTPRequestHandler):
    def do_POST(self):
        self.rfile.read(int(self.headers['Content-Length']))
        self.send_response(self.server.code)
        if self.server.code == 302:
            self.send_header('Location', '/must-not-follow')
        data = self.server.body
        self.send_header('Content-Length', str(len(data) + self.server.extra_length))
        self.end_headers()
        self.wfile.write(data)

    def log_message(self, *args):
        pass


class LiveTests(unittest.TestCase):
    def test_early_frame_and_document_override_while_main_model_is_still_loading(self):
        from unittest.mock import Mock, patch
        desktop = Mock()
        desktop.permitted.return_value = True
        lobby = Window('1', 98, 'unity', 'Unity', 'Library')
        pdf = Window('2', 103, 'com.apple.Preview', '미리보기', '과제자료.pdf (8/12)')
        desktop.active.return_value = lobby
        initial = live.StartingModel()
        with patch.dict('os.environ', QEV_PARENT_PID='98'), running(live.Handler) as (server, url):
            live.configure(server, initial, 'local', unity=True, desktop=desktop,
                auto_screen=True, camera_probe=lambda data: (dict(person=True, eyesOpen=True), None))
            def frame():
                req = Request(url+'/api/study-frame', data=b'\xff\xd8\xfftest', headers={
                    'Content-Type': 'image/jpeg', 'Origin': url, 'X-Session-Token': server.token,
                    'X-Unity-Focused': '1'})
                with urlopen(req, timeout=2) as response:
                    return json.load(response)
            with server.screen:
                first = frame()
                self.assertEqual(first['state'], 'other')
                self.assertTrue(first['provisional'])
                desktop.active.return_value = pdf
                result = frame()
                self.assertEqual(result['state'], 'studying')
                self.assertTrue(result['screen_engaged'])
                self.assertNotIn('과제자료', json.dumps(result, ensure_ascii=False))
                backend = Mock()
                server.backend = backend
                for pose, state in [('other', 'studying'), ('phone', 'phone'), ('away', 'away'), ('drowsy', 'drowsy')]:
                    scores = dict(paper=.01, screen=.06, phone=0, other=0, away=0, drowsy=0)
                    scores[pose]=.93
                    backend.classify_pose.return_value = dict(mode='fast', state=pose, probabilities=scores)
                    current = frame()
                    self.assertEqual(current['state'], state)
                    self.assertFalse(current.get('provisional'))
                    if state == 'studying':
                        self.assertGreaterEqual(current['probabilities']['studying'], .85)
                desktop.capture.assert_not_called()

    def test_first_response_cannot_claim_learning_without_a_visible_person(self):
        model = live.StartingModel()
        for hints in [{}, dict(person=False), dict(person=False, empty=False)]:
            self.assertFalse(model.classify_pose(b'fixture', hints=hints)['observed'])

    def test_window_poll_picks_up_late_permission_and_clears_revoked_state(self):
        from unittest.mock import Mock
        desktop = Mock()
        desktop.permitted.return_value = False
        desktop.active.return_value = None
        with running(live.Handler) as (server, origin):
            live.configure(server, Mock(), 'Fixture', unity=True, desktop=desktop, auto_screen=True)
            with server.screen:
                def post(path):
                    call = Request(origin + path, data=b'', headers={
                        'Origin': origin, 'X-Session-Token': server.token, 'X-Check-Screen-Permission': '1'})
                    with urlopen(call) as response:
                        return json.load(response)
                self.assertFalse(post('/api/study/permission')['enabled'])
                desktop.permitted.return_value = True
                self.assertTrue(post('/api/study-window').get('screen_enabled'))
                self.assertTrue(server.screen.enabled)
                desktop.permitted.return_value = False
                self.assertFalse(post('/api/study/permission')['enabled'])
                self.assertFalse(server.screen.enabled)

    def test_empty_camera_preempts_busy_model_without_screen_access(self):
        from unittest.mock import Mock
        backend = Mock()
        desktop = Mock()
        desktop.permitted.return_value = False
        result = dict(mode='fast', state='away', camera_confirmed=True,
                      probabilities=dict(away=1, phone=0, paper=0, screen=0, other=0, drowsy=0))
        with running(live.Handler) as (server, url):
            live.configure(server, backend, 'fixture', unity=True, desktop=desktop,
                           auto_screen=True, camera_probe=lambda frame: ({}, result))
            req = Request(url+'/api/study-frame', data=b'\xff\xd8\xfffixture', headers={
                'Content-Type': 'image/jpeg', 'Origin': url, 'X-Session-Token': server.token})
            with server.screen, server.model_lock, urlopen(req, timeout=2) as response:
                frame = json.load(response)
            self.assertEqual(frame['state'], 'away')
            self.assertTrue(frame['camera_confirmed'] and frame['camera_only'])
            backend.classify_pose.assert_not_called()
            desktop.permitted.assert_called_once()  # Initialization only, never on the empty frame.
            desktop.capture.assert_not_called()

    def test_study_frame_automatically_checks_the_active_window_after_permission(self):
        class Desktop:
            active_window = Window('11', 22, 'chrome.exe', 'Chrome', '교재.pdf')
            allowed = False

            def permitted(self):
                return self.allowed

            def active(self):
                return self.active_window

            def capture(self, window):
                return window.title.encode(), ''

        class Camera:
            device = 'fixture'

            def classify_pose(self, _):
                return {'state': 'screen', 'mode': 'fast',
                        'probabilities': dict(paper=.04, screen=.86, phone=0, other=.1, away=0, drowsy=0)}

            def classify_screen(self, image, **kwargs):
                return 'study' if image == '교재.pdf'.encode() else 'other'

        with running(live.Handler) as (server, endpoint):
            desktop = Desktop()
            live.configure(server, Camera(), 'Fixture', unity=True, desktop=desktop, auto_screen=True)
            with server.screen:
                def post(path, data=b'', content_type='application/json', token=server.token):
                    request = Request(endpoint + path, data=data, headers={
                        'Origin': endpoint, 'X-Session-Token': token, 'Content-Type': content_type})
                    with urlopen(request) as response:
                        return json.load(response)

                camera = b'\xff\xd8\xfffixture'
                with self.assertRaises(HTTPError) as rejected:
                    post('/api/study/permission', token='')
                self.assertEqual(rejected.exception.code, 403)
                rejected.exception.close()
                self.assertFalse(post('/api/study-frame', camera, 'image/jpeg')['observed'])
                self.assertFalse(post('/api/study/permission')['enabled'])
                self.assertFalse(post('/api/study-frame', camera, 'image/jpeg')['observed'])
                desktop.allowed = True
                def first_observation():
                    result = post('/api/study-frame', camera, 'image/jpeg')
                    if not result['observed']:
                        server.screen.pending.result(2)
                        result = post('/api/study-frame', camera, 'image/jpeg')
                    return result
                self.assertEqual(first_observation()['state'], 'studying')
                self.assertTrue(server.screen.enabled)
                combined = post('/api/study-frame', camera, 'image/jpeg')
                self.assertEqual(combined['state'], 'studying')
                self.assertEqual(set(combined['probabilities']), {'studying', 'phone', 'other', 'away', 'drowsy'})
                self.assertNotIn('교재.pdf', json.dumps(combined, ensure_ascii=False))
                desktop.active_window = Window('99', 33, 'discord.exe', 'Discord', '친구와 대화')
                changed = first_observation()
                self.assertEqual(changed['state'], 'other')
                self.assertGreater(changed['window_revision'], combined['window_revision'])
                desktop.active_window = Window('11', 22, 'chrome.exe', 'Chrome', '새 영상 - YouTube')
                with server.model_lock:
                    preview = post('/api/study-window')
                self.assertEqual(preview['screen'], 'other')
                self.assertGreater(preview['window_revision'], changed['window_revision'])
                self.assertNotIn('YouTube', json.dumps(preview))
                self.assertEqual(first_observation()['state'], 'other')

    def test_focus_switch_and_parallel_capture_with_camera_priority(self):
        from unittest.mock import Mock, patch
        captured = threading.Event()
        desk = Mock()
        desk.permitted.return_value = True
        external = Window('1', 101, 'pdf', 'Reader', 'Lecture')
        unity = Window('2', 98, 'unity', 'Editor', 'Inspector')
        desk.active.return_value = unity

        def capture(window):
            captured.set()
            return b'paper', ''
        desk.capture.side_effect = capture
        model = Mock()
        model.classify_screen.return_value = 'study'
        model.classify_pose.return_value = {'mode': 'fast', 'state': 'screen',
            'probabilities': dict(paper=.03, screen=.92, phone=0, away=0, drowsy=0, other=.05)}
        with patch.dict('os.environ', QEV_PARENT_PID='98'), running(live.Handler) as (server, url):
            live.configure(server, model, 'test', unity=True, desktop=desk, auto_screen=True)
            def frame(focus):
                req = Request(url+'/api/study-frame', data=b'\xff\xd8\xfftest', headers={
                    'Content-Type': 'image/jpeg', 'Origin': url, 'X-Session-Token': server.token,
                    'X-Unity-Focused': '1' if focus else '0', 'X-Study-Overlay': '987'})
                with urlopen(req) as response:
                    return json.load(response)
            with server.screen:
                self.assertEqual(frame(True).get('state'), 'other')
                self.assertEqual(desk.overlay_pid, 987)
                desk.capture.assert_not_called()
                desk.active.return_value = external
                self.assertEqual(frame(True)['state'], 'studying')  # Native foreground changed before Unity's callback.
                captured.clear()
                server.screen.suspend()
                def phone(_):
                    self.assertTrue(captured.wait(2))
                    return {'mode': 'fast', 'state': 'phone', 'probabilities':
                            dict(paper=0, screen=.05, phone=.95, away=0, drowsy=0, other=0)}
                model.classify_pose.side_effect = phone
                self.assertEqual(frame(False)['state'], 'phone')
                desk.active.return_value = unity
                self.assertEqual(frame(True)['state'], 'phone')
                self.assertIsNone(server.screen.current)
                model.classify_pose.side_effect = None
                desk.active.return_value = Window('2', 98, 'unity', 'Editor', 'Inspector')
                count = desk.capture.call_count
                self.assertEqual(frame(False)['state'], 'other')
                self.assertEqual(count, desk.capture.call_count)

    def test_model_protocol_errors_remain_unknown(self):
        for code, body, extra in ((500, b'failed', 0), (302, b'', 0),
                                  (200, b'not json', 0), (200, b'{}', 20)):
            with self.subTest(code=code, body=body), running(ModelReply) as (server, endpoint):
                server.code, server.body, server.extra_length = code, body, extra
                result = probe.infer(endpoint, {}, timeout=2)
                self.assertFalse(result['ok'])
                self.assertEqual(result['state'], 'unknown')

    def test_truncated_generation_cannot_count_as_study(self):
        with running(ModelReply) as (server, endpoint):
            server.code, server.extra_length = 200, 0
            server.body = json.dumps({'choices': [{'finish_reason': 'length', 'message': {
                'content': '{"state":"reading_writing","reason":"paper"}'}}]}).encode()
            result = probe.infer(endpoint, {})
            self.assertTrue(result['ok'])
            self.assertFalse(result['valid'])
            self.assertEqual(result['state'], 'unknown')

    def test_web_page_requires_exact_host_and_does_not_start_camera(self):
        with running(live.Handler) as (server, endpoint):
            live.configure(server, InMemoryBackend(), 'Test model')
            with urlopen(endpoint) as response:
                page = response.read().decode()
                self.assertIn('카메라 시작', page)
                self.assertIn(server.token, page)
                self.assertIn("connect-src 'self'", response.headers['Content-Security-Policy'])
            with self.assertRaises(HTTPError) as error:
                urlopen(Request(endpoint, headers={'Host': 'other.example'}))
            self.assertEqual(error.exception.code, 403)
            error.exception.close()

    def test_cross_origin_and_missing_token_rejected_before_inference(self):
        with running(live.Handler) as (server, endpoint):
            backend = InMemoryBackend()
            live.configure(server, backend, 'Test model')
            for origin, token in (('https://example.com', server.token), (endpoint, '')):
                request = Request(endpoint + '/api/infer', data=b'\xff\xd8\xfftest', headers={
                    'Origin': origin, 'X-Session-Token': token, 'Content-Type': 'image/jpeg'})
                with self.assertRaises(HTTPError) as error:
                    urlopen(request)
                self.assertEqual(error.exception.code, 403)
                error.exception.close()
            self.assertEqual(backend.frames, [])

    def test_invalid_image_rejected_and_unavailable_model_shown_as_error(self):
        with running(live.Handler) as (server, endpoint):
            live.configure(server, UnavailableBackend(), 'Test model')
            for body, expected in ((b'bad', 400), (b'\xff\xd8\xfftest', 502)):
                request = Request(endpoint + '/api/infer', data=body, headers={
                    'Origin': endpoint, 'X-Session-Token': server.token, 'Content-Type': 'image/jpeg'})
                with self.assertRaises(HTTPError) as error:
                    urlopen(request)
                self.assertEqual(error.exception.code, expected)
                self.assertNotIn('state', json.loads(error.exception.read()))
                error.exception.close()

    def test_frame_is_passed_in_memory_and_config_has_one_second_fast_mode(self):
        with running(live.Handler) as (server, endpoint):
            backend = InMemoryBackend()
            live.configure(server, backend, 'Test model')
            with urlopen(endpoint + '/api/config') as response:
                config = json.load(response)
            self.assertEqual(config['interval_ms'], 1000)
            self.assertEqual(config['mode'], 'fast')
            data = b'\xff\xd8\xfftest'
            request = Request(endpoint + '/api/infer', data=data, headers={
                'Origin': endpoint, 'X-Session-Token': server.token, 'Content-Type': 'image/jpeg'})
            with urlopen(request) as response:
                result = json.load(response)
            self.assertEqual(result['state'], 'studying')
            self.assertEqual(backend.frames, [data])

    def test_busy_model_rejects_another_request_instead_of_queueing(self):
        with running(live.Handler) as (server, endpoint):
            backend = InMemoryBackend()
            live.configure(server, backend, 'Test model')
            server.busy.acquire()
            try:
                request = Request(endpoint + '/api/infer', data=b'\xff\xd8\xfftest', headers={
                    'Origin': endpoint, 'X-Session-Token': server.token, 'Content-Type': 'image/jpeg'})
                with self.assertRaises(HTTPError) as error:
                    urlopen(request)
                self.assertEqual(error.exception.code, 429)
                error.exception.close()
                self.assertEqual(backend.frames, [])
            finally:
                server.busy.release()


class InMemoryBackend:
    device = 'test'

    def __init__(self):
        self.frames = []

    def classify(self, data):
        self.frames.append(data)
        return {'ok': True, 'state': 'studying', 'probabilities': {
            'studying': .7, 'phone': .1, 'other': .05, 'away': .1, 'drowsy': .05},
            'confidence': .7, 'seconds': .01, 'mode': 'fast', 'device': self.device}


class UnavailableBackend:
    device = 'test'

    def classify(self, data):
        raise RuntimeError('Unavailable model')


if __name__ == '__main__':
    unittest.main()
