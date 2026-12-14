"""Manual webcam test UI: browser -> loopback -> local VLM. No frame storage."""
import argparse
import errno
import sys
from contextlib import nullcontext
import html
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import os
from pathlib import Path
import secrets
import threading

from qev_backend import QEVBackend
from desktop_capture import desktop_provider
from screen_study import ScreenStudy, attentive_scores, combine

ROOT = Path(__file__).resolve().parent


class StartingModel(QEVBackend):
    """Native camera evidence is available before the larger model is loaded."""
    mode = 'fast'
    device = 'local'
    model_label = 'Vision'
    warming = True

    def __init__(self):
        self.phone_detector = None

    def classify_pose(self, data, *, hints):
        if not hints or not hints.get('person'):
            return dict(ok=True, mode=self.mode, observed=False, warming=True)
        scores = dict(paper=0., screen=1., phone=0., other=0., away=0., drowsy=0.)
        return dict(mode=self.mode, state='screen', probabilities=scores, provisional=True)

    def classify_screen(self, image, **kwargs):
        from screen_study import paper_evidence
        return 'study' if paper_evidence(kwargs['title'], kwargs['words']) else 'unknown'


def load_in_background(server, loader, progress):
    def prepare():
        try:
            full = loader()
            progress('prime')
            full.prime_camera()
            # Switch at a frame boundary so both checks see the same model.
            with server.busy:
                server.backend = full
                server.camera_probe = full.camera_precheck
            progress('model_ready')
        except Exception as error:
            print('STUDY_ERROR exception ' + type(error).__name__, flush=True)
            server.model_failed = True
    thread = threading.Thread(target=prepare, name='study-model-loader', daemon=True)
    thread.start()
    return thread


def configure(server, backend, model_label, *, unity=False, desktop=None, auto_screen=False, camera_probe=None):
    server.backend = backend
    server.model_failed = False
    server.camera_probe = camera_probe
    server.origin = f'http://127.0.0.1:{server.server_port}'
    server.token = os.environ.get('QEV_SESSION_TOKEN') or secrets.token_urlsafe(32)
    server.model_label = model_label
    server.busy = threading.Lock()
    server.model_lock = threading.Lock()
    server.unity = unity
    server.auto_screen = unity and auto_screen

    def classify_screen(image, title, words):
        return server.backend.classify_screen(image, model_lock=server.model_lock, title=title, words=words)

    server.screen = ScreenStudy(desktop, classify_screen, int(os.environ.get('QEV_PARENT_PID') or 0)) if desktop else None
    if server.screen and server.auto_screen and desktop.permitted():
        server.screen.enable()


class Handler(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass  # Do not log frames or model observations.

    def send(self, status, body, content_type='application/json; charset=utf-8'):
        if isinstance(body, dict):
            body = json.dumps(body, ensure_ascii=False).encode()
        self.send_response(status)
        self.send_header('Content-Type', content_type)
        self.send_header('Content-Length', str(len(body)))
        self.send_header('Cache-Control', 'no-store')
        self.send_header('X-Content-Type-Options', 'nosniff')
        self.send_header('Referrer-Policy', 'no-referrer')
        self.send_header('Permissions-Policy', 'camera=(self), microphone=()')
        self.send_header('Content-Security-Policy',
                         "default-src 'self'; script-src 'self'; style-src 'self'; "
                         "connect-src 'self'; img-src 'self' blob:; media-src 'self' blob:; "
                         "object-src 'none'; frame-ancestors 'none'; base-uri 'none'")
        self.end_headers()
        try:
            self.wfile.write(body)
        except (BrokenPipeError, ConnectionResetError):
            pass

    def fail(self, status, message):
        self.send(status, {'ok': False, 'error': message})

    def allowed_host(self):
        return self.headers.get('Host') == self.server.origin.removeprefix('http://')

    def do_GET(self):
        if not self.allowed_host():
            return self.fail(403, '허용되지 않은 주소입니다.')
        if self.path == '/' and not self.server.unity:
            page = (ROOT / 'index.html').read_text(encoding='utf-8')
            page = page.replace('__SESSION_TOKEN__', self.server.token)
            page = page.replace('__MODEL_LABEL__', html.escape(self.server.model_label))
            return self.send(200, page.encode(), 'text/html; charset=utf-8')
        if self.path in ('/app.js', '/style.css') and not self.server.unity:
            mime = 'text/javascript' if self.path.endswith('.js') else 'text/css'
            return self.send(200, (ROOT / self.path[1:]).read_bytes(), mime + '; charset=utf-8')
        if self.path == '/api/config':
            return self.send(200, {'interval_ms': 250 if self.server.unity else 1000, 'mode': getattr(self.server.backend, 'mode', 'fast'),
                                   'device': self.server.backend.device,
                                   'study_protocol': 18 if self.server.unity else 0,
                                   'model_ready': not isinstance(self.server.backend, StartingModel),
                                   'screen_capture': self.server.screen is not None,
                                   'screen_enabled': bool(self.server.screen and self.server.screen.enabled),
                                   'model': self.server.model_label})
        if self.path == '/favicon.ico':
            return self.send(204, b'')
        self.fail(404, '찾을 수 없습니다.')

    def do_POST(self):
        if (not self.allowed_host() or self.headers.get('Origin') != self.server.origin or
                not secrets.compare_digest(self.headers.get('X-Session-Token', ''), self.server.token)):
            return self.fail(403, '이 테스트 화면에서 시작해 주세요.')
        # A preloaded model starts before the desktop status window exists.
        if self.server.unity and self.server.screen and self.path in ('/api/study-frame', '/api/study-window'):
            overlay = self.headers.get('X-Study-Overlay', '')
            if overlay.isascii() and overlay.isdecimal() and len(overlay) <= 10:
                self.server.screen.desktop.overlay_pid = int(overlay)
        if self.server.unity and self.path == '/api/study/permission':
            return self.screen_permission()
        if self.server.unity and self.path == '/api/study-window':
            screen = self.server.screen
            if screen and self.server.auto_screen:
                screen.refresh_permission(force=self.headers.get('X-Check-Screen-Permission') == '1')
            revision, evidence, document = screen.preview_source() if screen else (0, 'unknown', False)
            return self.send(200, {'ok': True, 'window_revision': revision, 'screen': evidence,
                                   'document': document,
                                   'screen_capture': screen is not None,
                                   'screen_enabled': bool(screen and screen.enabled)})
        expected = '/api/study-frame' if self.server.unity else '/api/infer'
        if self.path != expected:
            return self.fail(404, '찾을 수 없습니다.')
        if self.server.model_failed:
            return self.fail(503, '로컬 모델을 불러오지 못했습니다. 다시 시도해 주세요.')
        if self.headers.get('Content-Type') != 'image/jpeg' or self.headers.get('Transfer-Encoding'):
            return self.fail(400, 'JPEG 사진만 지원합니다.')
        try:
            length = int(self.headers.get('Content-Length', '0'))
            if not 0 < length <= 2 * 1024 * 1024:
                return self.fail(413, '사진 크기는 2 MiB 이하여야 합니다.')
            self.connection.settimeout(10)
            data = self.rfile.read(length)
            if len(data) != length or not data.startswith(b'\xff\xd8\xff'):
                raise ValueError('Incomplete image')
        except (OSError, ValueError):
            return self.fail(400, '사진을 읽지 못했습니다.')
        if not self.server.busy.acquire(blocking=False):
            return self.fail(429, '이전 사진을 분석 중입니다. 잠시 후 다시 시도합니다.')
        try:
            if self.server.unity:
                screen = self.server.screen
                lobby = self.headers.get('X-Unity-Focused') == '1'
                # Presence checks need no GPU, active-window grant, or screen result.
                probe = self.server.camera_probe
                hints, camera = probe(data) if probe else (None, None)
                window, revision = None, screen.revision if screen else 0
                if camera is None:
                    if not lobby and screen and self.server.auto_screen:
                        screen.refresh_permission(force=not screen.enabled)
                    if screen:
                        window, revision = screen.foreground()
                        if window:
                            # Native focus can change before Unity's focus event.
                            lobby = window.pid == screen.game_pid
                    if screen and window and not lobby:
                        screen.observe(window, just_sampled=True)
                    with self.server.model_lock:
                        camera = (self.server.backend.classify_pose(data, hints=hints) if probe
                                  else self.server.backend.classify_pose(data))
                result = {'ok': True, 'mode': camera['mode']}
                if camera.get('observed', True):
                    scores = camera['probabilities']
                    evidence = 'lobby' if lobby else 'unknown'
                    source = ''
                    if not lobby and screen and hints and hints.get('person'):
                        scores = attentive_scores(scores, hints.get('eyesOpen'))
                    uses_screen = max(scores, key=scores.get) in ('paper', 'screen') and scores['paper'] <= .5
                    # A laptop's own screen is outside its webcam's field of view.
                    if not lobby and screen and (uses_screen or camera['state'] == 'other'):
                        evidence, source = screen.result_for(window, with_reason=True)
                        if (evidence == 'study' and source == 'document'
                                and camera['state'] in ('other', 'screen', 'paper')
                                and (not hints or hints.get('person') is not False or uses_screen)):
                            scores = dict(paper=0., screen=1., phone=0., other=0., away=0., drowsy=0.)
                            uses_screen = True
                        elif not uses_screen:
                            evidence = 'unknown'
                    # Only credit native-only reading with a verified article,
                    # open eyes and no hand/device candidates during model startup.
                    reading = (source == 'document' and evidence == 'study' and hints and
                               hints.get('eyesOpen') and not hints.get('hand'))
                    result['provisional'] = bool(camera.get('provisional') and not reading)
                    result['screen_engaged'] = uses_screen and scores['paper'] + scores['screen'] >= .65
                    result['camera_only'] = not uses_screen
                    result.update(combine(scores, evidence))
                    result['camera_confirmed'] = (camera.get('camera_confirmed') is True and
                        result.get('state') in ('phone', 'away') and result['state'] == camera['state'])
                    if not result['observed']:
                        result['reason'] = screen.reason if screen else 'screen_unsupported'
                else:
                    result.update(observed=False, screen='unknown',
                                  reason='model_warming' if camera.get('warming') else 'camera_unreadable')
                if screen and not lobby and result.get('camera_only') is False and screen.revision != revision:
                    result = {'ok': True, 'mode': camera['mode'], 'observed': False, 'screen_engaged': True,
                              'screen': 'unknown', 'reason': 'screen_analyzing'}
                result['window_revision'] = revision
            else:
                result = self.server.backend.classify(data)
        except Exception as error:
            # Exception types are sufficient for debugging; never log a frame.
            print(f'QEV inference failed: {type(error).__name__}', flush=True)
            return self.fail(502, '모델 분석 중 오류가 발생했습니다. 실행 터미널을 확인해 주세요.')
        finally:
            self.server.busy.release()
        self.send(200, result)

    def screen_permission(self):
        screen = self.server.screen
        if screen is None:
            return self.fail(404, '이 기기에서 화면 분석을 사용할 수 없습니다.')
        try:
            return self.send(200, {'ok': True, 'enabled': screen.refresh_permission(force=True)})
        except (OSError, ValueError):
            return self.fail(400, '화면 기록 권한을 확인하지 못했습니다.')


def start_parent_watchdog():
    """Exit even if Unity crashes or reloads without managed cleanup."""
    parent = os.environ.get('QEV_PARENT_PID')
    if not parent:
        return
    import psutil
    import time
    try:
        owner = psutil.Process(int(parent))
        created = owner.create_time()
    except (ValueError, psutil.Error):
        raise RuntimeError('Parent process is unavailable')
    def watch():
        while True:
            time.sleep(2)
            try:
                if not owner.is_running() or owner.create_time() != created:
                    os._exit(0)
            except psutil.Error:
                os._exit(0)
    threading.Thread(target=watch, daemon=True).start()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--model-dir', type=Path, required=True)
    parser.add_argument('--cache-dir', type=Path, required=True)
    parser.add_argument('--device', choices=('auto', 'mps', 'cuda', 'cpu'), default='auto')
    parser.add_argument('--port', type=int, default=8770)
    parser.add_argument('--mode', choices=('fast',), default='fast')
    parser.add_argument('--unity-study', action='store_true')
    parser.add_argument('--auto-screen', action='store_true')
    args = parser.parse_args()
    os.environ['HF_HUB_OFFLINE'] = '1'
    os.environ['TRANSFORMERS_OFFLINE'] = '1'
    os.environ['HF_HUB_DISABLE_TELEMETRY'] = '1'
    def progress(stage):
        if args.unity_study:
            print('STUDY_STAGE ' + stage, flush=True)

    progress('python')
    start_parent_watchdog()
    print(f'Loading QEV-0.8B {args.mode} (local files only)…', flush=True)
    def load_model():
        return QEVBackend.load(args.model_dir, args.cache_dir, args.device, args.mode, progress=progress)
    early = args.unity_study and sys.platform == 'darwin'
    backend = StartingModel() if early else load_model()
    if not early and args.unity_study and os.environ.get('CAMPUS_QEV_PRIME_CAMERA') == '1':
        progress('prime')
        backend.prime_camera()
    progress('bind')
    server = ThreadingHTTPServer(('127.0.0.1', args.port), Handler)
    mode_label = '속도 모드' if args.mode == 'fast' else '정확도 우선'
    progress('capture')
    desktop = desktop_provider() if args.unity_study else None
    configure(server, backend, f'{backend.model_label} · {mode_label} · 1초 간격',
              unity=args.unity_study, desktop=desktop, auto_screen=args.auto_screen,
              camera_probe=backend.camera_precheck)
    progress('listening')
    if early:
        load_in_background(server, load_model, progress)
    else:
        print(f'Model ready: {backend.mode} / {backend.device}', flush=True)
    print(f'Webcam test: {server.origin} (camera starts only after your click)', flush=True)
    try:
        with server.screen or nullcontext():
            server.serve_forever()
    except KeyboardInterrupt:
        pass
    finally:
        server.server_close()


if __name__ == '__main__':
    try:
        main()
    except Exception as error:
        if '--unity-study' in sys.argv:
            if isinstance(error, ImportError):
                cause = 'dependency'
            elif isinstance(error, FileNotFoundError):
                cause = 'missing'
            elif isinstance(error, PermissionError):
                cause = 'denied'
            elif isinstance(error, MemoryError) or 'out of memory' in str(error).lower():
                cause = 'memory'
            elif isinstance(error, OSError) and error.errno in (errno.EADDRINUSE, 10048):
                cause = 'port'
            else:
                cause = 'exception'
            print(f'STUDY_ERROR {cause} {type(error).__name__}', flush=True)
        raise
