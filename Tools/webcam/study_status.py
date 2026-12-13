"""Windows non-activating study status window. The parent sends one label per line."""
import ctypes
from ctypes import wintypes
from queue import Empty, SimpleQueue
import sys
from threading import Thread


class MonitorInfo(ctypes.Structure):
    _fields_ = [('size', wintypes.DWORD), ('monitor', wintypes.RECT),
                ('work', wintypes.RECT), ('flags', wintypes.DWORD)]


def run():
    user = ctypes.WinDLL('user32', use_last_error=True)
    kernel = ctypes.WinDLL('kernel32', use_last_error=True)
    gdi = ctypes.WinDLL('gdi32', use_last_error=True)
    hwnd, integer, handle = wintypes.HWND, ctypes.c_int, wintypes.HANDLE
    user.CreateWindowExW.argtypes = [wintypes.DWORD, wintypes.LPCWSTR, wintypes.LPCWSTR,
                                     wintypes.DWORD, integer, integer, integer, integer,
                                     hwnd, handle, handle, ctypes.c_void_p]
    user.CreateWindowExW.restype = hwnd
    kernel.GetModuleHandleW.argtypes = [wintypes.LPCWSTR]
    kernel.GetModuleHandleW.restype = handle
    user.GetForegroundWindow.restype = hwnd
    user.MonitorFromWindow.argtypes = [hwnd, wintypes.DWORD]
    user.MonitorFromWindow.restype = handle
    user.GetMonitorInfoW.argtypes = [handle, ctypes.POINTER(MonitorInfo)]
    user.SetWindowPos.argtypes = [hwnd, hwnd, integer, integer, integer, integer, wintypes.UINT]
    user.SetWindowTextW.argtypes = [hwnd, wintypes.LPCWSTR]
    user.SetWindowDisplayAffinity.argtypes = [hwnd, wintypes.DWORD]
    user.SetLayeredWindowAttributes.argtypes = [hwnd, wintypes.DWORD, wintypes.BYTE, wintypes.DWORD]
    user.DestroyWindow.argtypes = [hwnd]
    user.SendMessageW.argtypes = [hwnd, wintypes.UINT, wintypes.WPARAM, wintypes.LPARAM]
    gdi.GetStockObject.argtypes = [integer]
    gdi.GetStockObject.restype = handle

    # Layered and transparent lets mouse input pass through to the app underneath.
    extended_style = 0x08000000 | 0x00080000 | 0x00000080 | 0x00000020
    style = 0x80000000 | 0x00000200 | 0x00000080 | 0x00000001
    window = user.CreateWindowExW(extended_style, 'STATIC', '모델 준비 중', style,
                                  0, 0, 186, 32, None, None, kernel.GetModuleHandleW(None), None)
    if not window:
        return

    try:
        # Exclude this window from local display capture. The Layered flag is also
        # respected by the screen grabber, which requests no layered windows.
        user.SetWindowDisplayAffinity(window, 0x11)
        user.SetLayeredWindowAttributes(window, 0, 235, 0x02)
        user.SendMessageW(window, 0x0030, gdi.GetStockObject(17), 1)

        labels = SimpleQueue()

        def read_labels():
            try:
                for line in sys.stdin:
                    labels.put(line.strip()[:96])
            finally:
                labels.put(None)

        Thread(target=read_labels, daemon=True).start()
        last_monitor = None
        message = wintypes.MSG()
        while True:
            monitor = user.MonitorFromWindow(user.GetForegroundWindow(), 1)
            bounds = MonitorInfo(ctypes.sizeof(MonitorInfo))
            if monitor and user.GetMonitorInfoW(monitor, ctypes.byref(bounds)):
                area = bounds.work
                position = (monitor, area.right, area.top)
                if position != last_monitor:
                    user.SetWindowPos(window, hwnd(-1), area.right - 198, area.top + 10,
                                      186, 32, 0x0010 | 0x0040)
                    last_monitor = position
            while user.PeekMessageW(ctypes.byref(message), None, 0, 0, 1):
                if message.message == 0x0012:
                    return
                user.TranslateMessage(ctypes.byref(message))
                user.DispatchMessageW(ctypes.byref(message))
            try:
                label = labels.get(timeout=.25)
            except Empty:
                continue
            if label is None:
                return
            user.SetWindowTextW(window, label)
    finally:
        user.DestroyWindow(window)


if __name__ == '__main__' and sys.platform == 'win32':
    run()
