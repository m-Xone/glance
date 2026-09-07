"""Find out what is selected in the foreground Explorer window / desktop."""
import ctypes
import ctypes.wintypes as wt
import os

user32 = ctypes.WinDLL("user32", use_last_error=True)
kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)

EXPLORER_CLASSES = {"CabinetWClass", "ExploreWClass"}
DESKTOP_CLASSES = {"Progman", "WorkerW"}
FILE_PANE_CLASSES = {"DirectUIHWND", "SysListView32"}


class GUITHREADINFO(ctypes.Structure):
    _fields_ = [("cbSize", wt.DWORD), ("flags", wt.DWORD), ("hwndActive", wt.HWND),
                ("hwndFocus", wt.HWND), ("hwndCapture", wt.HWND), ("hwndMenuOwner", wt.HWND),
                ("hwndMoveSize", wt.HWND), ("hwndCaret", wt.HWND), ("rcCaret", wt.RECT)]


def class_name(hwnd):
    if not hwnd:
        return ""
    buf = ctypes.create_unicode_buffer(256)
    user32.GetClassNameW(hwnd, buf, 256)
    return buf.value


def focused_control(hwnd):
    """Keyboard-focus window: ask the foreground thread first (tid 0), then the frame's thread."""
    for tid in (0, user32.GetWindowThreadProcessId(hwnd, None)):
        gti = GUITHREADINFO()
        gti.cbSize = ctypes.sizeof(GUITHREADINFO)
        if user32.GetGUIThreadInfo(tid, ctypes.byref(gti)) and gti.hwndFocus:
            return gti.hwndFocus
    return None


def ancestor_classes(hwnd, limit=12):
    out = []
    while hwnd and len(out) < limit:
        out.append(class_name(hwnd))
        hwnd = user32.GetParent(hwnd)
    return out


def window_kind(hwnd):
    cls = class_name(hwnd)
    if cls in EXPLORER_CLASSES:
        return "explorer"
    if cls in DESKTOP_CLASSES:
        return "desktop"
    return None


def process_name(hwnd):
    pid = wt.DWORD()
    user32.GetWindowThreadProcessId(hwnd, ctypes.byref(pid))
    h = kernel32.OpenProcess(0x1000, False, pid.value)  # PROCESS_QUERY_LIMITED_INFORMATION
    if not h:
        return ""
    try:
        buf = ctypes.create_unicode_buffer(1024)
        size = wt.DWORD(1024)
        if kernel32.QueryFullProcessImageNameW(h, 0, buf, ctypes.byref(size)):
            return os.path.basename(buf.value).lower()
        return ""
    finally:
        kernel32.CloseHandle(h)


TEXT_EDIT_CLASSES = {"Edit", "RichEdit20W", "RichEditD2DPT"}


def foreground_file_pane(debug=None):
    """Return (kind, hwnd) if the foreground window is Explorer/desktop and the user is not
    typing in a real text control (rename box / classic edit). Windows 11 often leaves keyboard
    focus in its WinUI address/search island even after a file is clicked, so anything that is
    not an edit control counts as the file pane; the caller still requires a selected file."""
    hwnd = user32.GetForegroundWindow()
    kind = window_kind(hwnd)
    if not kind:
        return None
    focus = focused_control(hwnd)
    chain = ancestor_classes(focus)
    fcls = chain[0] if chain else ""
    if debug:
        debug(f"space in {kind}: focus={fcls!r} chain={chain}")
    if fcls in TEXT_EDIT_CLASSES:
        return None
    if fcls not in FILE_PANE_CLASSES and "SHELLDLL_DefView" not in chain:
        return None                      # address bar / search box / ribbon
    return kind, hwnd


class ShellSelection:
    """Per-thread COM helper (Shell.Application). Create one per thread that uses it."""

    def __init__(self):
        import pythoncom
        import win32com.client
        pythoncom.CoInitialize()
        self.pythoncom = pythoncom
        self.client = win32com.client
        self.shell = win32com.client.Dispatch("Shell.Application")
        self._cache = {}

    def _explorer_doc(self, hwnd):
        doc = self._cache.get(hwnd)
        if doc is not None:
            try:
                doc.Folder  # still alive?
                return doc
            except Exception:
                self._cache.pop(hwnd, None)
        for w in self.shell.Windows():
            try:
                if int(w.HWND) == hwnd:
                    doc = w.Document
                    self._cache[hwnd] = doc
                    return doc
            except Exception:
                continue
        return None

    def _desktop_doc(self):
        doc = self._cache.get("desktop")
        if doc is not None:
            return doc
        pc, vc = self.pythoncom, self.client
        loc = vc.VARIANT(pc.VT_I4, 0)                         # CSIDL_DESKTOP
        root = vc.VARIANT(pc.VT_EMPTY, None)
        hwnd_out = vc.VARIANT(pc.VT_BYREF | pc.VT_I4, 0)
        # SWC_DESKTOP = 8, SWFO_NEEDDISPATCH = 1
        w = self.shell.Windows().FindWindowSW(loc, root, 8, hwnd_out, 1)
        if w is None:
            return None
        doc = w.Document
        self._cache["desktop"] = doc
        return doc

    def _browser_entries(self, kind, hwnd):
        """IWebBrowser2 entries for this Explorer frame (one per tab) or the desktop."""
        if kind == "desktop":
            pc, vc = self.pythoncom, self.client
            w = self.shell.Windows().FindWindowSW(vc.VARIANT(pc.VT_I4, 0), vc.VARIANT(pc.VT_EMPTY, None),
                                                  8, vc.VARIANT(pc.VT_BYREF | pc.VT_I4, 0), 1)
            return [w] if w is not None else []
        out = []
        for w in self.shell.Windows():
            try:
                if int(w.HWND) == hwnd:
                    out.append(w)
            except Exception:
                continue
        return out

    def _view_selection(self, w):
        """Selection through IShellBrowser -> active IShellView -> IFolderView. Unlike
        Document.SelectedItems this works for cloud/sync folders and picks the active tab."""
        from win32com.shell import shell as sh, shellcon
        pc = self.pythoncom
        sp = w._oleobj_.QueryInterface(pc.IID_IServiceProvider)
        sb = sp.QueryService(sh.SID_STopLevelBrowser, sh.IID_IShellBrowser)
        sv = sb.QueryActiveShellView()
        try:
            if not user32.IsWindowVisible(sv.GetWindow()):
                return None                     # inactive tab
        except Exception:
            pass
        try:
            dobj = sv.GetItemObject(shellcon.SVGIO_SELECTION, pc.IID_IDataObject)
        except Exception:
            return []                           # nothing selected
        paths = []
        try:
            arr = sh.SHCreateShellItemArrayFromDataObject(dobj)
            for i in range(arr.GetCount()):
                item = arr.GetItemAt(i)
                try:
                    paths.append(item.GetDisplayName(shellcon.SIGDN_FILESYSPATH))
                except Exception:
                    paths.append(item.GetDisplayName(shellcon.SIGDN_DESKTOPABSOLUTEPARSING))
        except Exception:
            import win32con
            stg = dobj.GetData((win32con.CF_HDROP, None, pc.DVASPECT_CONTENT, -1, pc.TYMED_HGLOBAL))
            n = sh.DragQueryFile(stg.data_handle, -1)
            paths = [sh.DragQueryFile(stg.data_handle, i) for i in range(n)]
        return paths

    def selected_paths(self, kind, hwnd, debug=None):
        try:
            entries = self._browser_entries(kind, hwnd)
            if debug and not entries:
                debug(f"  no shell window entry for {kind} hwnd={hwnd}")
            for w in entries:
                try:
                    paths = self._view_selection(w)
                except Exception as e:
                    if debug:
                        debug(f"  view selection failed: {e!r}")
                    paths = None
                if paths is None:
                    continue
                if not paths:
                    try:  # legacy fallback
                        paths = [it.Path for it in w.Document.SelectedItems()]
                    except Exception:
                        paths = []
                return [p for p in paths if p and not p.startswith("::") and os.path.exists(p)]
            return []
        except Exception as e:
            if debug:
                debug(f"  selected_paths failed: {e!r}")
            return []
