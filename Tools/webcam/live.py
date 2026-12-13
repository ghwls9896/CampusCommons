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
from screen_study import ScreenStudy, combine

ROOT = Path(__file__).resolve().parent


def configure(server, backend, model_label, *, unity=False, desktop=None, auto_screen=False):
    server.backend = backend
    server.origin = f'http://127.0.0.1:{server.server_port}'
    server.token = os.environ.get('QEV_SESSION_TOKEN') or secrets.token_urlsafe(32)
    server.model_label = model_label
    server.busy = threading.Lock()
    server.model_lock = threading.Lock()
    server.unity = unity
    server.auto_screen = unity and auto_screen

    def classify_screen(image, title, words):
        return backend.classify_screen(image, model_lock=server.model_lock, title=title, words=words)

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
                                   'study_protocol': 14 if self.server.unity else 0,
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
            revision, evidence = screen.preview() if screen else (0, 'unknown')
            return self.send(200, {'ok': True, 'window_revision': revision, 'screen': evidence})
        expected = '/api/study-frame' if self.server.unity else '/api/infer'
        if self.path != expected:
            return self.fail(404, '찾을 수 없습니다.')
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
                # A grant in System Settings can arrive after the model is ready.
                # This check is silent. Only the foreground game requests OS permission.
                if not lobby and screen and self.server.auto_screen and not screen.enabled and screen.desktop.permitted():
                    screen.enable()
                window, revision = screen.foreground() if screen else (None, 0)
                if window:
                    # Native foreground identity is authoritative even if Unity's focus event is late.
                    lobby = window.pid == screen.game_pid
                with self.server.model_lock:
                    if screen and window and not lobby:
                        # The worker can capture and OCR while the camera owns the model.
                        screen.observe(window, just_sampled=True)
                    camera = self.server.backend.classify_pose(data)
                result = {'ok': True, 'mode': camera['mode']}
                if camera.get('observed', True):
                    scores = camera['probabilities']
                    evidence = 'lobby' if lobby else 'unknown'
                    if not lobby and screen and camera['state'] in ('paper', 'screen') and scores['paper'] <= .5:
                        evidence = screen.result_for(window)
                    result['screen_engaged'] = camera['state'] in ('paper', 'screen') and scores['paper'] <= .5 and scores['paper'] + scores['screen'] >= .75
                    result['camera_only'] = camera['state'] not in ('paper', 'screen') or scores['paper'] > .5
                    result.update(combine(scores, evidence))
                    if not result['observed']:
                        result['reason'] = screen.reason if screen else 'screen_unsupported'
                else:
                    result.update(observed=False, screen='unknown', reason='camera_unreadable')
                if screen and not lobby and result.get('screen_engaged') and screen.revision != revision:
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
            if screen.desktop.permitted():
                screen.enable()
            return self.send(200, {'ok': True, 'enabled': screen.enabled})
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
    backend = QEVBackend.load(args.model_dir, args.cache_dir, args.device, args.mode, progress=progress)
    if args.unity_study and os.environ.get('CAMPUS_QEV_PRIME_CAMERA') == '1':
        progress('prime')
        backend.prime_camera()
    progress('bind')
    server = ThreadingHTTPServer(('127.0.0.1', args.port), Handler)
    mode_label = '속도 모드' if args.mode == 'fast' else '정확도 우선'
    progress('capture')
    desktop = desktop_provider() if args.unity_study else None
    configure(server, backend, f'{backend.model_label} · {mode_label} · 1초 간격',
              unity=args.unity_study, desktop=desktop, auto_screen=args.auto_screen)
    progress('listening')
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
