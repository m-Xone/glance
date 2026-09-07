"""Global low-level keyboard hook that fires a callback when Space is pressed
in a context we care about (decided by `decide`, which must be fast)."""
import ctypes
import ctypes.wintypes as wt
import threading

user32 = ctypes.WinDLL("user32", use_last_error=True)
kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)

WH_KEYBOARD_LL = 13
WM_KEYDOWN, WM_KEYUP, WM_SYSKEYDOWN, WM_SYSKEYUP = 0x100, 0x101, 0x104, 0x105
VK_SPACE, VK_SHIFT, VK_CONTROL, VK_MENU, VK_LWIN, VK_RWIN = 0x20, 0x10, 0x11, 0x12, 0x5B, 0x5C
LLKHF_INJECTED = 0x10

LRESULT = ctypes.c_ssize_t
HOOKPROC = ctypes.WINFUNCTYPE(LRESULT, ctypes.c_int, wt.WPARAM, wt.LPARAM)


class KBDLLHOOKSTRUCT(ctypes.Structure):
    _fields_ = [("vkCode", wt.DWORD), ("scanCode", wt.DWORD), ("flags", wt.DWORD),
                ("time", wt.DWORD), ("dwExtraInfo", ctypes.c_void_p)]


user32.SetWindowsHookExW.restype = wt.HHOOK
user32.SetWindowsHookExW.argtypes = [ctypes.c_int, HOOKPROC, wt.HINSTANCE, wt.DWORD]
user32.CallNextHookEx.restype = LRESULT
user32.CallNextHookEx.argtypes = [wt.HHOOK, ctypes.c_int, wt.WPARAM, wt.LPARAM]
user32.UnhookWindowsHookEx.argtypes = [wt.HHOOK]
user32.GetAsyncKeyState.restype = ctypes.c_short


def modifier_down():
    for vk in (VK_SHIFT, VK_CONTROL, VK_MENU, VK_LWIN, VK_RWIN):
        if user32.GetAsyncKeyState(vk) & 0x8000:
            return True
    return False


class SpaceHook(threading.Thread):
    """decide() -> object|None, called on the hook thread on a plain Space keydown.
    If it returns a truthy value the keystroke is swallowed and on_trigger(value) runs."""

    def __init__(self, decide, on_trigger, on_error=None):
        super().__init__(daemon=True, name="SpaceHook")
        self.decide = decide
        self.on_trigger = on_trigger
        self.on_error = on_error
        self._hook = None
        self._swallow_up = False
        self._down = False
        self._proc = HOOKPROC(self._callback)   # keep a reference alive

    def _callback(self, n_code, w_param, l_param):
        if n_code >= 0:
            kb = ctypes.cast(l_param, ctypes.POINTER(KBDLLHOOKSTRUCT)).contents
            if kb.vkCode == VK_SPACE:
                if w_param in (WM_KEYDOWN, WM_SYSKEYDOWN):
                    if self._down:                      # auto-repeat
                        if self._swallow_up:
                            return 1
                        return user32.CallNextHookEx(None, n_code, w_param, l_param)
                    self._down = True
                    if not modifier_down():
                        try:
                            ctx = self.decide()
                        except Exception as e:
                            ctx = None
                            if self.on_error:
                                self.on_error(f"decide raised: {e!r}")
                        if ctx:
                            self._swallow_up = True
                            try:
                                self.on_trigger(ctx)
                            except Exception:
                                pass
                            return 1
                elif w_param in (WM_KEYUP, WM_SYSKEYUP):
                    self._down = False
                    if self._swallow_up:
                        self._swallow_up = False
                        return 1
        return user32.CallNextHookEx(None, n_code, w_param, l_param)

    def run(self):
        self._hook = user32.SetWindowsHookExW(WH_KEYBOARD_LL, self._proc, None, 0)
        if not self._hook:
            err = ctypes.WinError(ctypes.get_last_error())
            if self.on_error:
                self.on_error(f"SetWindowsHookEx failed: {err}")
            raise err
        msg = wt.MSG()
        while user32.GetMessageW(ctypes.byref(msg), None, 0, 0) > 0:
            user32.TranslateMessage(ctypes.byref(msg))
            user32.DispatchMessageW(ctypes.byref(msg))
        user32.UnhookWindowsHookEx(self._hook)
