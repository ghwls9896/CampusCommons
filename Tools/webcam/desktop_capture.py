"""Capture the single display containing the foreground window."""
from base64 import b64decode
from functools import lru_cache
from io import BytesIO
import json
import os
from pathlib import Path
import subprocess
import sys

from screen_study import Window

MAC_HELPER = Path(os.environ.get('CAMPUS_STUDY_HELPER_DIR') or Path(__file__).resolve().parent) / 'study-window'


@lru_cache(maxsize=1)
def _vision():
    import ctypes
    try:
        lib = ctypes.CDLL(str(MAC_HELPER.with_name('libstudy_camera.dylib')))
        read = getattr(lib, 'study_camera_hands', None) or lib.study_camera_evidence
        read.argtypes = [ctypes.c_char_p, ctypes.c_int32, ctypes.POINTER(ctypes.c_float)]
        read.restype = ctypes.c_int32
        return read
    except (OSError, AttributeError):
        return None


def camera_evidence(jpeg):
    if sys.platform != 'darwin' or not MAC_HELPER.is_file():
        return {}
    read = _vision()
    if read is None:  # Existing editor installs before protocol 16.
        return MacDesktop().call('camera', data=jpeg, timeout=2)
    import ctypes
    center = (ctypes.c_float * 4)()
    mask = read(jpeg, len(jpeg), center)
    if not mask & 1:
        return {}
    hands = [tuple(center[:2])] if mask & 4 else []
    if mask & 32:
        hands.append(tuple(center[2:]))
    return dict(person=bool(mask & 2), hand=bool(mask & 4), hand_centers=hands,
                hand_center=hands[0] if hands else None,
                eyesOpen=bool(mask & 8), empty=bool(mask & 16))


def desktop_provider():
    if sys.platform == 'darwin' and MAC_HELPER.is_file():
        return MacDesktop()
    if sys.platform == 'win32':
        try:
            return WindowsDesktop()
        except (ImportError, OSError):
            return None
    return None


class MacDesktop:
    def call(self, *args, timeout=3, data=None):
        try:
            result = subprocess.run([str(MAC_HELPER), *args], capture_output=True, input=data,
                                    timeout=timeout, check=True,
                                    env={**os.environ, 'CAMPUS_WINDOW_PARENT': str(os.getpid()),
                                         'CAMPUS_STATUS_PID': str(getattr(self, 'overlay_pid', os.environ.get('CAMPUS_STATUS_PID', 0)))})
            return json.loads(result.stdout)
        except (OSError, ValueError, subprocess.SubprocessError):
            return {}

    def permitted(self):
        return self.call('permission').get('permitted', False)

    def active(self):
        item = self.call('active').get('window')
        return Window(**item) if item else None

    def capture(self, window):
        payload = self.call('capture', window.id, str(window.pid), window.display, timeout=10)
        return b64decode(payload.get('image', ''), validate=True), payload.get('words', '')


class WindowsDesktop:
    def __init__(self):
        import ctypes
        from ctypes import wintypes

        class MonitorInfo(ctypes.Structure):
            _fields_ = [('size', wintypes.DWORD), ('monitor', wintypes.RECT),
                        ('work', wintypes.RECT), ('flags', wintypes.DWORD)]

        self.ctypes = ctypes
        self.types = wintypes
        self.monitor_info = MonitorInfo
        self.user = ctypes.WinDLL('user32', use_last_error=True)
        from mss import MSS
        self.grabber = MSS
        # The dedicated worker needs desktop pixel coordinates at every monitor scale.
        ctypes.WinDLL('shcore').SetProcessDpiAwareness(2)
        self.user.GetWindowRect.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.RECT)]
        self.user.GetWindow.argtypes = [wintypes.HWND, wintypes.UINT]
        self.user.GetWindow.restype = wintypes.HWND
        self.user.GetForegroundWindow.restype = wintypes.HWND
        self.user.GetWindowThreadProcessId.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.DWORD)]
        self.user.GetWindowTextW.argtypes = [wintypes.HWND, wintypes.LPWSTR, ctypes.c_int]
        self.user.IsWindowVisible.argtypes = [wintypes.HWND]
        self.user.IsIconic.argtypes = [wintypes.HWND]
        self.user.MonitorFromWindow.argtypes = [wintypes.HWND, wintypes.DWORD]
        self.user.MonitorFromWindow.restype = wintypes.HANDLE
        self.user.GetMonitorInfoW.argtypes = [wintypes.HANDLE, ctypes.POINTER(MonitorInfo)]

    def permitted(self):
        return True

    def window(self, hwnd):
        import psutil

        if not hwnd or not self.user.IsWindowVisible(hwnd) or self.user.IsIconic(hwnd):
            return None
        pid = self.types.DWORD()
        self.user.GetWindowThreadProcessId(hwnd, self.ctypes.byref(pid))
        title = self.ctypes.create_unicode_buffer(512)
        if not self.user.GetWindowTextW(hwnd, title, len(title)):
            return None
        try:
            app = psutil.Process(pid.value).name()
        except (psutil.NoSuchProcess, psutil.AccessDenied):
            return None
        monitor, bounds = self.monitor_bounds(hwnd)
        rect = self.window_rect(hwnd)
        if not bounds or not rect:
            return None
        return Window(str(hwnd), pid.value, app, app.removesuffix('.exe'), title.value, str((monitor, bounds)), str(rect))

    def active(self):
        return self.window(self.user.GetForegroundWindow())

    def monitor_bounds(self, hwnd):
        monitor = self.user.MonitorFromWindow(hwnd, 0)
        info = self.monitor_info(self.ctypes.sizeof(self.monitor_info))
        if not monitor or not self.user.GetMonitorInfoW(monitor, self.ctypes.byref(info)):
            return None, None
        area = info.monitor
        return monitor, (area.left, area.top, area.right, area.bottom)

    def window_rect(self, hwnd):
        rect = self.types.RECT()
        if self.user.GetWindowRect(hwnd, self.ctypes.byref(rect)):
            return rect.left, rect.top, rect.right, rect.bottom

    def covers(self, hwnd):
        seen = {hwnd}
        overlay = getattr(self, 'overlay_pid', int(os.environ.get('CAMPUS_STATUS_PID', 0)))
        while hwnd := self.user.GetWindow(hwnd, 3):  # GW_HWNDPREV, higher in Z order
            if hwnd in seen:
                break
            seen.add(hwnd)
            if not self.user.IsWindowVisible(hwnd) or self.user.IsIconic(hwnd):
                continue
            pid = self.types.DWORD()
            self.user.GetWindowThreadProcessId(hwnd, self.ctypes.byref(pid))
            rect = self.window_rect(hwnd)
            if rect and pid.value != overlay:
                yield rect

    def capture(self, window):
        from PIL import Image

        if self.active() != window:
            return b'', ''
        hwnd = int(window.id)
        monitor, bounds = self.monitor_bounds(hwnd)
        rect = self.window_rect(hwnd)
        if not rect or str(rect) != window.geometry or str((monitor, bounds)) != window.display:
            return b'', ''
        left, top = max(rect[0], bounds[0]), max(rect[1], bounds[1])
        right, bottom = min(rect[2], bounds[2]), min(rect[3], bounds[3])
        if left >= right or top >= bottom:
            return b'', ''
        covered = set(self.covers(hwnd))
        with self.grabber() as grabber:
            shot = grabber.grab((left, top, right, bottom))
        covered.update(self.covers(hwnd))
        if self.active() != window:
            return b'', ''
        with Image.frombytes('RGB', shot.size, shot.bgra, 'raw', 'BGRX') as image, BytesIO() as stream:
            for x, y, end_x, end_y in covered:
                if x < right and end_x > left and y < bottom and end_y > top:
                    image.paste(0, (max(0, x-left), max(0, y-top),
                                    min(right, end_x)-left, min(bottom, end_y)-top))
            image.thumbnail((1280, 1280))
            image.save(stream, format='JPEG', quality=85)
            return stream.getvalue(), ''
