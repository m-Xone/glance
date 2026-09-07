"""Glance — press Space in Explorer (or on the desktop) to preview the selected file."""
import ctypes
import ctypes.wintypes as wt
import os
import sys
import traceback

APP_DIR = os.path.dirname(os.path.abspath(__file__))
DATA_DIR = os.path.join(os.environ.get("LOCALAPPDATA", APP_DIR), "Glance")
CACHE_DIR = os.path.join(DATA_DIR, "cache")
LOG_PATH = os.path.join(DATA_DIR, "glance.log")
os.makedirs(DATA_DIR, exist_ok=True)

# QtWebEngine must be imported before the QApplication exists.
from PySide6 import QtWebEngineWidgets  # noqa: F401,E402
from PySide6.QtCore import QEvent, QFileInfo, QObject, QPoint, QRect, QSettings, QSize, Qt, QTimer, Signal  # noqa: E402
from PySide6.QtGui import QAction, QColor, QIcon, QPainter, QPen, QPixmap  # noqa: E402
from PySide6.QtWidgets import (QApplication, QFileIconProvider, QHBoxLayout, QLabel, QMainWindow, QMenu, QPushButton,  # noqa: E402
                               QStackedWidget, QSystemTrayIcon, QToolButton, QVBoxLayout, QWidget)

import explorer  # noqa: E402
import viewers  # noqa: E402
from keyhook import SpaceHook  # noqa: E402

user32 = ctypes.WinDLL("user32", use_last_error=True)
kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)

IMAGE_EXT = {".png", ".jpg", ".jpeg", ".jpe", ".jfif", ".gif", ".bmp", ".webp", ".ico", ".tif", ".tiff", ".cur", ".pbm", ".pgm", ".ppm", ".xbm", ".xpm"}
WEB_EXT = {".html", ".htm", ".xhtml", ".svg", ".md", ".markdown", ".mdown", ".mkd", ".mkdn",
           ".docx", ".docm", ".dotx", ".dotm", ".pptx", ".pptm", ".potx", ".potm"}
SHEET_EXT = {".xlsx", ".xlsm", ".xltx", ".xltm", ".csv", ".tsv"}
PDF_EXT = {".pdf"}
TEXT_EXT = {".txt", ".text", ".log", ".ini", ".cfg", ".conf", ".json", ".xml", ".yaml", ".yml", ".toml", ".csv",
            ".py", ".pyw", ".c", ".h", ".cpp", ".hpp", ".cc", ".hh", ".cs", ".go", ".rs", ".js", ".mjs", ".ts", ".tsx", ".jsx",
            ".java", ".kt", ".swift", ".rb", ".php", ".pl", ".lua", ".sh", ".bash", ".zsh", ".ps1", ".psm1", ".bat", ".cmd",
            ".sql", ".r", ".m", ".scala", ".hs", ".ex", ".exs", ".erl", ".clj", ".css", ".scss", ".less", ".vue", ".svelte",
            ".zig", ".nim", ".dart", ".glsl", ".hlsl", ".wgsl", ".cmake", ".mk", ".gradle", ".proto", ".graphql", ".tex",
            ".rst", ".adoc", ".org", ".nfo", ".diff", ".patch", ".gitignore", ".gitattributes", ".editorconfig", ".env",
            ".dockerfile", ".vtt", ".srt", ".sub", ".reg", ".inf", ".manifest", ".csproj", ".vcxproj", ".sln", ".plist"}
TEXT_NAMES = {"makefile", "dockerfile", "cmakelists.txt", "license", "readme", "changelog", "authors", "todo", "notice"}


def log(msg):
    try:
        with open(LOG_PATH, "a", encoding="utf-8") as f:
            f.write(msg.rstrip() + "\n")
    except OSError:
        pass


def make_icon():
    pm = QPixmap(64, 64)
    pm.fill(Qt.transparent)
    p = QPainter(pm)
    p.setRenderHint(QPainter.Antialiasing)
    p.setPen(Qt.NoPen)
    p.setBrush(QColor("#2d7ff9"))
    p.drawRoundedRect(2, 2, 60, 60, 14, 14)
    p.setPen(QPen(Qt.white, 5))
    p.setBrush(Qt.NoBrush)
    p.drawEllipse(QRect(12, 20, 40, 24))
    p.setBrush(Qt.white)
    p.setPen(Qt.NoPen)
    p.drawEllipse(QRect(26, 26, 12, 12))
    p.end()
    return QIcon(pm)


def light_palette():
    """Content is designed light; don't let a system dark theme bleed into tables/headers."""
    from PySide6.QtGui import QPalette
    p = QPalette()
    for role, col in (
        (QPalette.Window, "#f3f3f3"), (QPalette.WindowText, "#202020"), (QPalette.Base, "#ffffff"),
        (QPalette.AlternateBase, "#f7f9fc"), (QPalette.Text, "#202020"), (QPalette.Button, "#f0f0f0"),
        (QPalette.ButtonText, "#202020"), (QPalette.Highlight, "#2d7ff9"), (QPalette.HighlightedText, "#ffffff"),
        (QPalette.ToolTipBase, "#ffffff"), (QPalette.ToolTipText, "#202020"), (QPalette.Light, "#ffffff"),
        (QPalette.Midlight, "#e6e6e6"), (QPalette.Mid, "#c8c8c8"), (QPalette.Dark, "#a0a0a0"),
        (QPalette.Shadow, "#707070"), (QPalette.PlaceholderText, "#808080"), (QPalette.Link, "#0366d6"),
    ):
        p.setColor(role, QColor(col))
    p.setColor(QPalette.Disabled, QPalette.Text, QColor("#a0a0a0"))
    p.setColor(QPalette.Disabled, QPalette.ButtonText, QColor("#a0a0a0"))
    p.setColor(QPalette.Disabled, QPalette.WindowText, QColor("#a0a0a0"))
    return p


def force_foreground(hwnd):
    fg = user32.GetForegroundWindow()
    fg_tid = user32.GetWindowThreadProcessId(fg, None) if fg else 0
    cur = kernel32.GetCurrentThreadId()
    attached = False
    if fg_tid and fg_tid != cur:
        attached = bool(user32.AttachThreadInput(fg_tid, cur, True))
    user32.BringWindowToTop(hwnd)
    user32.SetForegroundWindow(hwnd)
    if attached:
        user32.AttachThreadInput(fg_tid, cur, False)


def window_rect(hwnd):
    r = wt.RECT()
    if user32.GetWindowRect(hwnd, ctypes.byref(r)):
        return QRect(r.left, r.top, r.right - r.left, r.bottom - r.top)
    return None


class Bridge(QObject):
    trigger = Signal(object)


class PreviewWindow(QMainWindow):
    def __init__(self):
        super().__init__()
        self.setWindowTitle("Glance")
        self.setWindowIcon(make_icon())
        self.setWindowFlags(Qt.Window | Qt.WindowStaysOnTopHint | Qt.WindowCloseButtonHint |
                            Qt.WindowMinMaxButtonsHint | Qt.CustomizeWindowHint | Qt.WindowTitleHint)
        self.settings = QSettings("Glance", "Glance")
        self.current_path = None
        self.source_hwnd = None
        self.shown = False
        self.viewer = None
        self.icon_provider = QFileIconProvider()

        root = QWidget()
        self.setCentralWidget(root)
        v = QVBoxLayout(root)
        v.setContentsMargins(0, 0, 0, 0)
        v.setSpacing(0)

        # ---- header
        header = QWidget()
        header.setObjectName("hdr")
        header.setFixedHeight(46)
        header.setStyleSheet("""
            #hdr{background:#f3f3f3;border-bottom:1px solid #d9d9d9;}
            QLabel{color:#222;}
            QToolButton{border:none;border-radius:6px;padding:2px 8px;font-size:15px;color:#333;}
            QToolButton:hover{background:#dcdcdc;} QToolButton:disabled{color:#bbb;}
            QPushButton{border:1px solid #c8c8c8;border-radius:6px;padding:4px 12px;background:#fff;color:#222;}
            QPushButton:hover{background:#eaeaea;}
            #close{border:none;border-radius:6px;font-size:18px;color:#444;padding:0 10px;}
            #close:hover{background:#e81123;color:#fff;}
        """)
        h = QHBoxLayout(header)
        h.setContentsMargins(12, 0, 8, 0)
        h.setSpacing(6)
        self.file_icon = QLabel()
        self.file_icon.setFixedSize(20, 20)
        self.name_lbl = QLabel()
        self.name_lbl.setStyleSheet("font-weight:600;font-size:10.5pt;")
        self.meta_lbl = QLabel()
        self.meta_lbl.setStyleSheet("color:#777;font-size:9.5pt;")
        self.prev_btn = QToolButton(text="◀")
        self.page_lbl = QLabel()
        self.page_lbl.setStyleSheet("color:#333;font-size:10pt;")
        self.next_btn = QToolButton(text="▶")
        self.prev_btn.clicked.connect(lambda: self.step_page(-1))
        self.next_btn.clicked.connect(lambda: self.step_page(1))
        for b in (self.prev_btn, self.next_btn):
            b.setFocusPolicy(Qt.NoFocus)
            b.setToolTip("Previous / next page (← →)")
        self.open_btn = QPushButton("Open ↗")
        self.open_btn.setFocusPolicy(Qt.NoFocus)
        self.open_btn.setToolTip("Open with the default app (Enter)")
        self.open_btn.clicked.connect(self.open_default)
        self.close_btn = QToolButton(text="✕")
        self.close_btn.setObjectName("close")
        self.close_btn.setFocusPolicy(Qt.NoFocus)
        self.close_btn.setToolTip("Close (Esc / Space)")
        self.close_btn.clicked.connect(self.hide_preview)
        h.addWidget(self.file_icon)
        h.addWidget(self.name_lbl)
        h.addWidget(self.meta_lbl)
        h.addStretch(1)
        h.addWidget(self.prev_btn)
        h.addWidget(self.page_lbl)
        h.addWidget(self.next_btn)
        h.addStretch(1)
        h.addWidget(self.open_btn)
        h.addWidget(self.close_btn)
        v.addWidget(header)

        # ---- viewers
        self.stack = QStackedWidget()
        v.addWidget(self.stack, 1)
        self.v_image = viewers.ImageViewer()
        self.v_text = viewers.TextViewer()
        self.v_web = viewers.WebViewer(CACHE_DIR)
        self.v_pdf = viewers.PdfViewer()
        self.v_sheet = viewers.SheetViewer()
        self.v_info = viewers.InfoViewer()
        for w in (self.v_image, self.v_text, self.v_web, self.v_pdf, self.v_sheet, self.v_info):
            self.stack.addWidget(w)
            w.pageChanged.connect(self._page_changed)
        self.error_lbl = QLabel(alignment=Qt.AlignCenter)
        self.error_lbl.setStyleSheet("color:#a00;font-size:11pt;padding:30px;")
        self.error_lbl.setWordWrap(True)
        self.stack.addWidget(self.error_lbl)

        self.poll = QTimer(self)
        self.poll.setInterval(250)
        self.poll.timeout.connect(self._poll)
        self.main_sel = None

        self.resize(1100, 760)

    # ------------------------------------------------------------ dispatch
    def pick_viewer(self, path):
        if os.path.isdir(path):
            return self.v_info
        name = os.path.basename(path).lower()
        ext = os.path.splitext(name)[1]
        if ext in IMAGE_EXT:
            return self.v_image
        if ext in PDF_EXT:
            return self.v_pdf
        if ext in WEB_EXT:
            return self.v_web
        if ext in SHEET_EXT:
            return self.v_sheet
        if ext in TEXT_EXT or name in TEXT_NAMES or name.startswith("."):
            return self.v_text
        if ext in (".zip", ".jar", ".whl", ".nupkg", ".xpi", ".cbz", ".epub"):
            return self.v_info
        try:
            if os.path.getsize(path) < 50_000_000 and convert_looks_like_text(path):
                return self.v_text
        except OSError:
            pass
        return self.v_info

    def load(self, path):
        self.current_path = path
        self.setWindowTitle(f"{os.path.basename(path) or path} — Glance")
        self.name_lbl.setText(os.path.basename(path) or path)
        self.file_icon.setPixmap(self.icon_provider.icon(QFileInfo(path)).pixmap(20, 20))
        old = self.viewer
        viewer = self.pick_viewer(path)
        try:
            viewer.load(path)
        except Exception as e:
            log(f"load failed for {path}: {traceback.format_exc()}")
            viewer.unload()
            try:
                viewer = self.v_info
                viewer.load(path)
                viewer.meta = f"Could not render: {type(e).__name__}: {e}"[:140]
            except Exception:
                self.error_lbl.setText(f"Could not preview this file.\n\n{e}")
                self.stack.setCurrentWidget(self.error_lbl)
                self.viewer = None
                self._page_changed(0, 1)
                return
        if old is not None and old is not viewer:
            old.unload()
        self.viewer = viewer
        self.stack.setCurrentWidget(viewer)
        self.meta_lbl.setText(("·  " + viewer.meta) if viewer.meta else "")
        self._page_changed(viewer.page(), viewer.pages())
        self._fit_window()

    # ------------------------------------------------------------ sizing (Quick Look style: window fits the content)
    def _screen(self):
        rect = window_rect(self.source_hwnd) if self.source_hwnd else None
        screen = QApplication.screenAt(rect.center()) if rect else None
        return screen or QApplication.primaryScreen()

    def _size_for(self, viewer, avail):
        maxw, maxh = int(avail.width() * 0.86), int(avail.height() * 0.90)
        minw, minh = 640, 460
        chrome_h = 46 + 38          # our header + native title bar
        nat = getattr(viewer, "natural", None)
        if nat is not None and nat.width() > 0 and nat.height() > 0:
            w, h = nat.width() + 40, nat.height() + chrome_h + 40
            k = min(1.0, maxw / w, maxh / h)
            return QSize(max(minw, int(w * k)), max(minh, int(h * k)))
        shape = getattr(viewer, "shape", None)
        if shape == "compact":
            return QSize(min(760, maxw), min(660, maxh))
        if shape == "wide":
            w = min(maxw, 1400)
            return QSize(w, min(maxh, int(w * 9 / 16) + chrome_h))
        return QSize(min(1150, maxw), min(820, maxh))

    def _fit_window(self):
        if self.viewer is None:
            return
        avail = self._screen().availableGeometry()
        size = self._size_for(self.viewer, avail.size())
        self.resize(size)
        self.move(avail.center() - QPoint(size.width() // 2, size.height() // 2))

    def _page_changed(self, cur, total):
        v = self.viewer
        paged = v is not None and total > 1
        for w in (self.prev_btn, self.page_lbl, self.next_btn):
            w.setVisible(paged)
        if paged:
            self.page_lbl.setText(v.page_label())
            self.prev_btn.setEnabled(cur > 0)
            self.next_btn.setEnabled(cur < total - 1)

    def step_page(self, d):
        if self.viewer and self.viewer.pages() > 1:
            self.viewer.go(self.viewer.page() + d)

    # ------------------------------------------------------------ show / hide
    def show_preview(self, kind, hwnd, paths):
        if not paths:
            return
        self.source_hwnd = hwnd
        try:
            self.load(paths[0])
        except Exception:
            log(traceback.format_exc())
        self.shown = True
        self.show()
        self.raise_()
        self.activateWindow()
        force_foreground(int(self.winId()))
        if self.main_sel is None:
            try:
                self.main_sel = explorer.ShellSelection()
            except Exception:
                log(traceback.format_exc())
        self.poll.start()

    def hide_preview(self, restore_focus=True):
        if not self.shown:
            return
        self.shown = False
        self.poll.stop()
        self.hide()
        if self.viewer is not None:
            self.viewer.unload()
            self.viewer = None
        self.current_path = None
        if restore_focus and self.source_hwnd and user32.IsWindow(self.source_hwnd):
            user32.SetForegroundWindow(self.source_hwnd)

    def closeEvent(self, e):
        e.ignore()
        self.hide_preview()

    def open_default(self):
        if self.current_path:
            path = self.current_path
            self.hide_preview(restore_focus=False)
            try:
                os.startfile(path)
            except OSError as ex:
                log(f"startfile failed: {ex}")

    # ------------------------------------------------------------ follow Explorer selection
    def _poll(self):
        if not self.shown:
            return
        fg = user32.GetForegroundWindow()
        if fg == int(self.winId()):
            return
        kind = explorer.window_kind(fg)
        if kind:
            if self.main_sel is None:
                return
            paths = self.main_sel.selected_paths(kind, fg)
            if paths and paths[0] != self.current_path:
                self.source_hwnd = fg
                self.load(paths[0])
            return
        pn = explorer.process_name(fg)
        if pn and pn not in ("explorer.exe", "python.exe", "pythonw.exe"):
            self.hide_preview(restore_focus=False)

    # ------------------------------------------------------------ keys (app-level filter so WebEngine can't eat them)
    def handle_key(self, ev):
        k, mods = ev.key(), ev.modifiers()
        v = self.viewer
        if k in (Qt.Key_Escape, Qt.Key_Space):
            self.hide_preview()
        elif k in (Qt.Key_Return, Qt.Key_Enter) or (k == Qt.Key_O and mods & Qt.ControlModifier):
            self.open_default()
        elif k == Qt.Key_C and mods & Qt.ControlModifier:
            if v:
                t = v.selected_text()
                if t:
                    QApplication.clipboard().setText(t)
        elif v is None:
            return False
        elif k in (Qt.Key_Right, Qt.Key_Left):
            d = 1 if k == Qt.Key_Right else -1
            if v.pages() > 1:
                self.step_page(d)
            else:
                v.scroll(d * 80, 0)
        elif k in (Qt.Key_Down, Qt.Key_Up):
            v.scroll(0, 80 if k == Qt.Key_Down else -80)
        elif k in (Qt.Key_PageDown, Qt.Key_PageUp):
            v.scroll_page(1 if k == Qt.Key_PageDown else -1)
        elif k == Qt.Key_Home:
            v.go(0)
        elif k == Qt.Key_End:
            v.go(v.pages() - 1)
        else:
            return False
        return True


def convert_looks_like_text(path):
    import convert
    return convert.looks_like_text(path)


class App(QObject):
    def __init__(self, qapp):
        super().__init__()
        self.qapp = qapp
        self.win = PreviewWindow()
        self.bridge = Bridge()
        self.bridge.trigger.connect(self.on_trigger)
        qapp.installEventFilter(self)
        self._setup_tray()
        self.hook = SpaceHook(self.decide, self.bridge.trigger.emit, on_error=log)
        self.hook.start()
        QTimer.singleShot(2500, self.win.v_web.ensure)   # pre-warm the web engine

    # runs on the hook thread — must be quick
    def decide(self):
        try:
            ctx = explorer.foreground_file_pane(debug=log)
            if not ctx:
                return None
            kind, hwnd = ctx
            if self.win.shown:
                return ("hide",)
            # No COM here: the hook callback must return fast, and shell calls made from
            # inside it come back empty. The main thread reads the selection instead.
            return ("show", kind, hwnd)
        except Exception:
            log("decide failed: " + traceback.format_exc())
            return None

    def on_trigger(self, ctx):
        try:
            if ctx[0] == "hide":
                self.win.hide_preview()
                return
            _, kind, hwnd = ctx
            if self.win.main_sel is None:
                self.win.main_sel = explorer.ShellSelection()
            paths = self.win.main_sel.selected_paths(kind, hwnd, debug=log)
            log(f"  selection: {paths[:3]}")
            if paths:
                self.win.show_preview(kind, hwnd, paths)
        except Exception:
            log(traceback.format_exc())

    def preview_now(self):
        """Tray action: preview whatever is selected in the most recent Explorer window/desktop."""
        try:
            if self.win.main_sel is None:
                self.win.main_sel = explorer.ShellSelection()
            sel = self.win.main_sel
            for w in sel.shell.Windows():
                try:
                    hwnd = int(w.HWND)
                    paths = sel.selected_paths("explorer", hwnd)
                    if paths:
                        self.win.show_preview("explorer", hwnd, paths)
                        return
                except Exception:
                    continue
            paths = sel.selected_paths("desktop", 0)
            if paths:
                self.win.show_preview("desktop", user32.GetForegroundWindow(), paths)
        except Exception:
            log(traceback.format_exc())

    def eventFilter(self, obj, ev):
        if ev.type() == QEvent.KeyPress and self.win.shown and self.win.isActiveWindow():
            if self.win.handle_key(ev):
                return True
        return False

    def _setup_tray(self):
        self.tray = QSystemTrayIcon(make_icon(), self)
        self.tray.setToolTip("Glance — select a file in Explorer and press Space")
        menu = QMenu()
        title = menu.addAction("Glance: press Space in Explorer to preview")
        title.setEnabled(False)
        menu.addAction("Preview selected file now", self.preview_now)
        menu.addAction("Close preview", self.win.hide_preview)
        menu.addSeparator()
        self.startup_action = QAction("Run at startup", menu, checkable=True)
        self.startup_action.setChecked(os.path.exists(startup_shortcut_path()))
        self.startup_action.triggered.connect(self.toggle_startup)
        menu.addAction(self.startup_action)
        menu.addAction("Open log folder", lambda: os.startfile(DATA_DIR))
        menu.addSeparator()
        menu.addAction("Quit Glance", self.quit)
        self.tray.setContextMenu(menu)
        self.tray.activated.connect(lambda r: self.preview_now() if r == QSystemTrayIcon.Trigger else None)
        self.tray.show()

    def toggle_startup(self, on):
        try:
            if on:
                create_startup_shortcut()
            elif os.path.exists(startup_shortcut_path()):
                os.remove(startup_shortcut_path())
        except Exception:
            log(traceback.format_exc())
        self.startup_action.setChecked(os.path.exists(startup_shortcut_path()))

    def quit(self):
        self.win.hide_preview(restore_focus=False)
        self.tray.hide()
        self.qapp.quit()


def startup_shortcut_path():
    return os.path.join(os.environ["APPDATA"], r"Microsoft\Windows\Start Menu\Programs\Startup", "Glance.lnk")


def create_startup_shortcut():
    import win32com.client
    pythonw = os.path.join(os.path.dirname(sys.executable), "pythonw.exe")
    if not os.path.exists(pythonw):
        pythonw = sys.executable
    shell = win32com.client.Dispatch("WScript.Shell")
    sc = shell.CreateShortcut(startup_shortcut_path())
    sc.TargetPath = pythonw
    sc.Arguments = f'"{os.path.abspath(__file__)}"'
    sc.WorkingDirectory = APP_DIR
    sc.Description = "Glance — Space-to-preview for Explorer"
    sc.Save()


IPC_NAME = "GlanceQuickPreviewIPC"


def single_instance():
    kernel32.CreateMutexW(None, False, "Local\\GlanceQuickPreviewMutex")
    return ctypes.get_last_error() != 183  # ERROR_ALREADY_EXISTS


def forward_to_running_instance(path):
    from PySide6.QtNetwork import QLocalSocket
    sock = QLocalSocket()
    sock.connectToServer(IPC_NAME)
    if sock.waitForConnected(1500):
        sock.write(os.path.abspath(path).encode("utf-8"))
        sock.flush()
        sock.waitForBytesWritten(1500)
        sock.disconnectFromServer()


class IpcServer(QObject):
    """Lets `glance.py <file>` (a second launch) show a preview in the running instance."""

    def __init__(self, app):
        super().__init__()
        from PySide6.QtNetwork import QLocalServer
        self.app = app
        QLocalServer.removeServer(IPC_NAME)
        self.server = QLocalServer(self)
        self.server.newConnection.connect(self._conn)
        self.server.listen(IPC_NAME)

    def _conn(self):
        sock = self.server.nextPendingConnection()
        if sock is None:
            return
        sock.readyRead.connect(lambda: self._read(sock))

    def _read(self, sock):
        path = bytes(sock.readAll()).decode("utf-8", "replace").strip()
        sock.disconnectFromServer()
        if path and os.path.exists(path):
            self.app.win.show_preview("cli", user32.GetForegroundWindow(), [path])


def main():
    arg = sys.argv[1] if len(sys.argv) > 1 and os.path.exists(sys.argv[1]) else None
    if not single_instance():
        if arg:
            QApplication.setAttribute(Qt.AA_ShareOpenGLContexts)
            qapp = QApplication(sys.argv)  # noqa: F841
            forward_to_running_instance(arg)
        return 0
    QApplication.setAttribute(Qt.AA_ShareOpenGLContexts)
    qapp = QApplication(sys.argv)
    qapp.setQuitOnLastWindowClosed(False)
    qapp.setApplicationName("Glance")
    qapp.setStyle("Fusion")
    qapp.setPalette(light_palette())
    app = App(qapp)
    ipc = IpcServer(app)  # noqa: F841
    if arg:
        app.win.show_preview("cli", user32.GetForegroundWindow(), [os.path.abspath(arg)])
    return qapp.exec()


if __name__ == "__main__":
    try:
        sys.exit(main())
    except Exception:
        log(traceback.format_exc())
        raise
