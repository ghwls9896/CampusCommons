"""Capture the single display containing the foreground window."""
from base64 import b64decode
from io import BytesIO
import json
import os
from pathlib import Path
import subprocess
import sys

from screen_study import Window

MAC_HELPER = Path(__file__).with_name('study-window')


def camera_evidence(jpeg):
    if sys.platform != 'darwin' or not MAC_HELPER.is_file():
        return {}
    return MacDesktop().call('camera', data=jpeg, timeout=2)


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
                                    env={**os.environ, 'CAMPUS_WINDOW_PARENT': str(os.getpid())})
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
        if not bounds:
            return None
        return Window(str(hwnd), pid.value, app, app.removesuffix('.exe'), title.value, str((monitor, bounds)))

    def active(self):
        return self.window(self.user.GetForegroundWindow())

    def monitor_bounds(self, hwnd):
        monitor = self.user.MonitorFromWindow(hwnd, 0)
        info = self.monitor_info(self.ctypes.sizeof(self.monitor_info))
        if not monitor or not self.user.GetMonitorInfoW(monitor, self.ctypes.byref(info)):
            return None, None
        area = info.monitor
        return monitor, (area.left, area.top, area.right, area.bottom)

    def capture(self, window):
        from PIL import Image

        if self.active() != window:
            return b'', ''
        monitor, bounds = self.monitor_bounds(int(window.id))
        if str((monitor, bounds)) != window.display:
            return b'', ''
        with self.grabber() as grabber:
            shot = grabber.grab(bounds)
        if self.active() != window:
            return b'', ''
        with Image.frombytes('RGB', shot.size, shot.bgra, 'raw', 'BGRX') as image, BytesIO() as stream:
            image.thumbnail((1280, 1280))
            image.save(stream, format='JPEG', quality=85)
            return stream.getvalue(), ''
