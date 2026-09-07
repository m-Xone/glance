"""Viewer widgets. Every viewer has: load(path), pages(), page(), go(i), scroll(dx,dy),
attribute `meta` (short text for the header) and signal pageChanged(cur, total)."""
import ctypes
import ctypes.wintypes as wt
import os
import time

from PySide6.QtCore import QPoint, QSize, Qt, QTimer, QUrl, Signal
from PySide6.QtGui import QFont, QImage, QImageReader, QMovie, QPixmap, QTextOption
from PySide6.QtWidgets import (QHBoxLayout, QLabel, QScrollArea, QSizePolicy, QStackedLayout,
                               QTableWidget, QTableWidgetItem, QTabWidget, QTextEdit,
                               QVBoxLayout, QWidget)

import convert

_MONO = None


def mono_font():
    """Created lazily: QFont needs a running QGuiApplication."""
    global _MONO
    if _MONO is None:
        f = QFont("Cascadia Mono", 10)
        if not f.exactMatch():
            f = QFont("Consolas", 10)
        _MONO = f
    return _MONO


class Viewer(QWidget):
    pageChanged = Signal(int, int)

    def __init__(self):
        super().__init__()
        self.meta = ""
        self.natural = None      # QSize of the content at its ideal size, if known
        self.shape = None        # or a hint: "compact" | "wide" | None
        self.setFocusPolicy(Qt.NoFocus)

    def pages(self):
        return 1

    def page(self):
        return 0

    def go(self, i):
        pass

    def scroll(self, dx, dy):
        pass

    def scroll_page(self, direction):
        self.scroll(0, direction * max(100, self.height() - 60))

    def unload(self):
        pass

    def page_label(self):
        return f"{self.page() + 1} / {self.pages()}"

    def selected_text(self):
        return ""


# ---------------------------------------------------------------- images
class ImageViewer(Viewer):
    def __init__(self):
        super().__init__()
        self.label = QLabel(self)
        self.label.setAlignment(Qt.AlignCenter)
        self.label.setStyleSheet("background:#e9e9e9;")
        lay = QVBoxLayout(self)
        lay.setContentsMargins(0, 0, 0, 0)
        lay.addWidget(self.label)
        self.pix = None
        self.movie = None

    def unload(self):
        if self.movie:
            self.movie.stop()
            self.label.setMovie(None)
            self.movie = None
        self.pix = None
        self.label.clear()

    def load(self, path):
        self.unload()
        reader = QImageReader(path)
        reader.setAutoTransform(True)
        size = reader.size()
        if path.lower().endswith(".gif") and reader.imageCount() != 1:
            self.movie = QMovie(path)
            self.movie.setCacheMode(QMovie.CacheAll)
            self.label.setMovie(self.movie)
            self.movie.start()
            self.natural = QSize(size) if size.isValid() else None
            self.meta = f"{size.width()} × {size.height()}  ·  animated GIF"
            self._fit()
            return
        # Downscale enormous images on read so the preview stays instant.
        screen = self.screen().size() if self.screen() else QSize(2560, 1440)
        if size.isValid() and (size.width() > screen.width() * 2 or size.height() > screen.height() * 2):
            scaled = size.scaled(screen * 2, Qt.KeepAspectRatio)
            reader.setScaledSize(scaled)
        img = reader.read()
        if img.isNull():
            raise ValueError(reader.errorString())
        self.pix = QPixmap.fromImage(img)
        self.natural = QSize(size) if size.isValid() else QSize(img.size())
        self.meta = f"{size.width()} × {size.height()}"
        self._fit()

    def resizeEvent(self, e):
        super().resizeEvent(e)
        self._fit()

    def _fit(self):
        area = self.label.size() - QSize(16, 16)
        if self.movie:
            fs = self.movie.frameRect().size()
            if fs.isValid() and (fs.width() > area.width() or fs.height() > area.height()):
                self.movie.setScaledSize(fs.scaled(area, Qt.KeepAspectRatio))
            else:
                self.movie.setScaledSize(QSize())
        elif self.pix:
            dpr = self.devicePixelRatioF()
            if self.pix.width() <= area.width() * dpr and self.pix.height() <= area.height() * dpr:
                p = QPixmap(self.pix)
            else:
                p = self.pix.scaled(area * dpr, Qt.KeepAspectRatio, Qt.SmoothTransformation)
            p.setDevicePixelRatio(dpr)
            self.label.setPixmap(p)


# ---------------------------------------------------------------- text / code
class TextViewer(Viewer):
    def __init__(self):
        super().__init__()
        self.edit = QTextEdit(self)
        self.edit.setReadOnly(True)
        self.edit.setFocusPolicy(Qt.NoFocus)
        self.edit.setFont(mono_font())
        self.edit.setStyleSheet("QTextEdit{background:#fff;color:#111;border:none;padding:6px;}")
        self.edit.setTextInteractionFlags(Qt.TextSelectableByMouse)
        lay = QVBoxLayout(self)
        lay.setContentsMargins(0, 0, 0, 0)
        lay.addWidget(self.edit)

    def unload(self):
        self.edit.clear()

    def load(self, path):
        text, truncated = convert.read_text(path)
        ext = os.path.splitext(path)[1].lower()
        wrap = ext in (".txt", ".log", ".text", "", ".nfo", ".rtf")
        self.edit.setLineWrapMode(QTextEdit.WidgetWidth if wrap else QTextEdit.NoWrap)
        self.edit.setWordWrapMode(QTextOption.WrapAtWordBoundaryOrAnywhere)
        html = None
        if len(text) < 400_000:
            html = convert.highlight_html(text, os.path.basename(path))
        if html:
            self.edit.setHtml(html)
        else:
            self.edit.setPlainText(text)
        doc = self.edit.document()
        doc.setDefaultFont(mono_font())
        opt = doc.defaultTextOption()
        opt.setTabStopDistance(4 * self.edit.fontMetrics().horizontalAdvance(" "))
        doc.setDefaultTextOption(opt)
        lines = text.count("\n") + 1
        self.meta = f"{lines:,} lines" + ("  ·  showing first 2 MB" if truncated else "")
        self.edit.verticalScrollBar().setValue(0)

    def scroll(self, dx, dy):
        if dy:
            sb = self.edit.verticalScrollBar()
            sb.setValue(sb.value() + dy)
        if dx:
            sb = self.edit.horizontalScrollBar()
            sb.setValue(sb.value() + dx)

    def go(self, i):
        sb = self.edit.verticalScrollBar()
        sb.setValue(sb.minimum() if i <= 0 else sb.maximum())

    def selected_text(self):
        return self.edit.textCursor().selectedText().replace(" ", "\n")


# ---------------------------------------------------------------- web (html, svg, markdown, docx, pptx)
class WebViewer(Viewer):
    def __init__(self, cache_dir):
        super().__init__()
        self.cache_dir = cache_dir
        self.view = None
        self._pages = 1
        self._page = 0
        self.lay = QVBoxLayout(self)
        self.lay.setContentsMargins(0, 0, 0, 0)

    def ensure(self):
        if self.view is not None:
            return
        from PySide6.QtWebEngineCore import QWebEngineSettings
        from PySide6.QtWebEngineWidgets import QWebEngineView
        self.view = QWebEngineView(self)
        self.view.setFocusPolicy(Qt.NoFocus)
        s = self.view.settings()
        s.setAttribute(QWebEngineSettings.LocalContentCanAccessRemoteUrls, True)
        s.setAttribute(QWebEngineSettings.LocalContentCanAccessFileUrls, True)
        s.setAttribute(QWebEngineSettings.JavascriptCanOpenWindows, False)
        s.setAttribute(QWebEngineSettings.PdfViewerEnabled, False)
        s.setAttribute(QWebEngineSettings.PluginsEnabled, False)
        s.setAttribute(QWebEngineSettings.ShowScrollBars, True)
        self.view.page().setBackgroundColor(Qt.white)
        self.lay.addWidget(self.view)
        self.view.setHtml("<html><body style='background:#fff'></body></html>")

    def unload(self):
        if self.view is not None:
            self.view.setHtml("<html><body style='background:#fff'></body></html>")
        self._pages, self._page = 1, 0

    def load(self, path):
        self.ensure()
        self._pages, self._page = 1, 0
        self.natural, self.shape = None, None
        ext = os.path.splitext(path)[1].lower()
        if ext in (".md", ".markdown", ".mdown", ".mkd", ".mkdn"):
            self._set_html(convert.markdown_html(path), os.path.dirname(path))
            self.meta = "Markdown"
        elif ext in (".docx", ".docm", ".dotx", ".dotm"):
            self._set_html(convert.docx_html(path), os.path.dirname(path))
            self.natural = QSize(1224, 1584)   # letter page at 2x
            self.meta = "Word document"
        elif ext in (".pptx", ".pptm", ".potx", ".potm"):
            html, sw, sh = convert.pptx_html(path)
            self._pages = max(1, html.count("<div class='slide'"))
            self.natural = QSize(int(sw * 1.6), int(sh * 1.6))
            self._set_html(html, os.path.dirname(path))
            self.meta = f"{self._pages} slide{'s' if self._pages != 1 else ''}"
        elif ext == ".svg":
            url = QUrl.fromLocalFile(path).toString()
            self._set_html(
                "<html><body style='margin:0;height:100vh;display:flex;align-items:center;justify-content:center;"
                "background:#e9e9e9'><img src='%s' style='max-width:96vw;max-height:96vh'></body></html>" % url,
                os.path.dirname(path))
            self.meta = "SVG"
        else:
            self.view.setUrl(QUrl.fromLocalFile(path))
            self.meta = "HTML"
        self.pageChanged.emit(self._page, self._pages)

    def _set_html(self, html, base_dir):
        if len(html.encode("utf-8")) < 1_500_000:
            self.view.setHtml(html, QUrl.fromLocalFile(base_dir.rstrip("\\/") + "/"))
        else:
            os.makedirs(self.cache_dir, exist_ok=True)
            fp = os.path.join(self.cache_dir, "preview.html")
            with open(fp, "w", encoding="utf-8") as f:
                f.write(html)
            url = QUrl.fromLocalFile(fp)
            url.setQuery("t=%d" % int(time.time() * 1000))
            self.view.setUrl(url)

    def pages(self):
        return self._pages

    def page(self):
        return self._page

    def go(self, i):
        if self.view is None:
            return
        if self._pages > 1:
            i = max(0, min(self._pages - 1, i))
            self._page = i
            self.view.page().runJavaScript(f"glanceGo({i})")
            self.pageChanged.emit(self._page, self._pages)
        else:
            self.view.page().runJavaScript(
                "window.scrollTo(0,0)" if i <= 0 else "window.scrollTo(0,document.body.scrollHeight)")

    def scroll(self, dx, dy):
        if self.view is not None:
            self.view.page().runJavaScript(f"window.scrollBy({dx},{dy})")


# ---------------------------------------------------------------- pdf
class PdfViewer(Viewer):
    MARGIN, GAP = 18, 14

    def __init__(self):
        super().__init__()
        self.area = QScrollArea(self)
        self.area.setWidgetResizable(True)
        self.area.setFocusPolicy(Qt.NoFocus)
        self.area.setVerticalScrollBarPolicy(Qt.ScrollBarAlwaysOn)
        self.area.setHorizontalScrollBarPolicy(Qt.ScrollBarAlwaysOff)
        self.area.viewport().installEventFilter(self)
        self.area.setStyleSheet("QScrollArea{border:none;background:#525659;} QWidget#pdfc{background:#525659;}")
        self.container = QWidget()
        self.container.setObjectName("pdfc")
        self.vbox = QVBoxLayout(self.container)
        self.vbox.setContentsMargins(self.MARGIN, self.MARGIN, self.MARGIN, self.MARGIN)
        self.vbox.setSpacing(self.GAP)
        self.vbox.addStretch(1)
        self.area.setWidget(self.container)
        lay = QVBoxLayout(self)
        lay.setContentsMargins(0, 0, 0, 0)
        lay.addWidget(self.area)
        self.doc = None
        self.labels = []
        self.tops = []
        self.sizes = []
        self.rendered = {}
        self.scale = 1.0
        self._cur = 0
        self._laid_out_width = -1
        self._relayout_timer = QTimer(self)
        self._relayout_timer.setSingleShot(True)
        self._relayout_timer.timeout.connect(self._relayout)
        self.area.verticalScrollBar().valueChanged.connect(self._on_scroll)

    def unload(self):
        for lbl in self.labels:
            self.vbox.removeWidget(lbl)
            lbl.deleteLater()
        self.labels, self.tops, self.sizes, self.rendered = [], [], [], {}
        if self.doc is not None:
            self.doc.close()
            self.doc = None

    def load(self, path):
        import fitz
        self.unload()
        self.doc = fitz.open(path)
        n = self.doc.page_count
        for i in range(n):
            lbl = QLabel()
            lbl.setAlignment(Qt.AlignCenter)
            lbl.setStyleSheet("background:#fff;")
            self.vbox.insertWidget(i, lbl, 0, Qt.AlignHCenter)
            self.labels.append(lbl)
        self.meta = f"{n} page{'s' if n != 1 else ''}"
        r = self.doc[0].rect if n else None
        self.natural = QSize(int(r.width * 2), int(r.height * 2)) if r else None
        self._cur = 0
        self.area.verticalScrollBar().setValue(0)
        self._relayout()

    def eventFilter(self, obj, ev):
        if obj is self.area.viewport() and ev.type() == ev.Type.Resize and self.doc is not None:
            if abs(self.area.viewport().width() - self._laid_out_width) > 2:
                self._relayout_timer.start(60)
        return False

    def _relayout(self):
        if self.doc is None:
            return
        keep = self._cur
        self._laid_out_width = self.area.viewport().width()
        avail = self._laid_out_width - 2 * self.MARGIN
        widest = max(p.rect.width for p in self.doc) or 612
        self.scale = max(0.2, min(avail / widest, 3.0))
        self.tops, self.sizes = [], []
        y = self.MARGIN
        for i, page in enumerate(self.doc):
            w, h = int(page.rect.width * self.scale), int(page.rect.height * self.scale)
            self.labels[i].setFixedSize(w, h)
            self.labels[i].clear()
            self.tops.append(y)
            self.sizes.append((w, h))
            y += h + self.GAP
        self.rendered = {}
        self.container.updateGeometry()
        self._render_visible()
        if keep:
            QTimer.singleShot(0, lambda: self.go(keep))

    def _on_scroll(self, _):
        self._render_visible()

    def _render_visible(self):
        if self.doc is None or not self.tops:
            return
        top = self.area.verticalScrollBar().value()
        bottom = top + self.area.viewport().height()
        dpr = self.devicePixelRatioF()
        import fitz
        for i, y in enumerate(self.tops):
            h = self.sizes[i][1]
            visible = y + h >= top - 400 and y <= bottom + 400
            if visible and i not in self.rendered:
                page = self.doc[i]
                mat = fitz.Matrix(self.scale * dpr, self.scale * dpr)
                pix = page.get_pixmap(matrix=mat, alpha=False)
                img = QImage(pix.samples, pix.width, pix.height, pix.stride, QImage.Format_RGB888).copy()
                qp = QPixmap.fromImage(img)
                qp.setDevicePixelRatio(dpr)
                self.labels[i].setPixmap(qp)
                self.rendered[i] = True
            elif not visible and i in self.rendered and (y + h < top - 3000 or y > bottom + 3000):
                self.labels[i].clear()
                del self.rendered[i]
        # current page = page covering the point 1/3 down the viewport
        probe = top + self.area.viewport().height() / 3
        cur = 0
        for i, y in enumerate(self.tops):
            if y - self.GAP <= probe:
                cur = i
        if cur != self._cur:
            self._cur = cur
        self.pageChanged.emit(self._cur, len(self.tops))

    def pages(self):
        return len(self.tops) or 1

    def page(self):
        return self._cur

    def go(self, i):
        if not self.tops:
            return
        i = max(0, min(len(self.tops) - 1, i))
        self.area.verticalScrollBar().setValue(self.tops[i] - self.MARGIN)

    def scroll(self, dx, dy):
        sb = self.area.verticalScrollBar()
        sb.setValue(sb.value() + dy)


# ---------------------------------------------------------------- spreadsheets
class SheetViewer(Viewer):
    def __init__(self):
        super().__init__()
        self.tabs = QTabWidget(self)
        self.tabs.setTabPosition(QTabWidget.South)
        self.tabs.setDocumentMode(True)
        self.tabs.setFocusPolicy(Qt.NoFocus)
        self.tabs.currentChanged.connect(self._tab_changed)
        lay = QVBoxLayout(self)
        lay.setContentsMargins(0, 0, 0, 0)
        lay.addWidget(self.tabs)
        self.sheets = []
        self.filled = set()
        self.shape = "wide"

    def unload(self):
        self.tabs.blockSignals(True)
        while self.tabs.count():
            w = self.tabs.widget(0)
            self.tabs.removeTab(0)
            w.deleteLater()
        self.tabs.blockSignals(False)
        self.sheets, self.filled = [], set()

    def load(self, path):
        self.unload()
        ext = os.path.splitext(path)[1].lower()
        self.sheets = convert.csv_sheets(path) if ext in (".csv", ".tsv") else convert.xlsx_sheets(path)
        self.tabs.blockSignals(True)
        for name, rows in self.sheets:
            t = QTableWidget()
            t.setFocusPolicy(Qt.NoFocus)
            t.setEditTriggers(QTableWidget.NoEditTriggers)
            t.setAlternatingRowColors(True)
            t.setStyleSheet("QTableWidget{background:#fff;alternate-background-color:#f7f9fc;gridline-color:#dfe3e8;font-size:10pt;}")
            self.tabs.addTab(t, name)
        self.tabs.blockSignals(False)
        self.tabs.setTabBarAutoHide(len(self.sheets) <= 1)
        n = len(self.sheets)
        rows0 = len(self.sheets[0][1]) if self.sheets else 0
        self.meta = f"{n} sheet{'s' if n != 1 else ''}  ·  {rows0:,} rows" + ("+" if rows0 >= convert.MAX_ROWS else "")
        self.tabs.setCurrentIndex(0)
        self._fill(0)
        self.pageChanged.emit(0, max(1, n))

    def _fill(self, i):
        if i in self.filled or i >= len(self.sheets):
            return
        self.filled.add(i)
        rows = self.sheets[i][1]
        t = self.tabs.widget(i)
        ncols = max((len(r) for r in rows), default=0)
        t.setRowCount(len(rows))
        t.setColumnCount(ncols)
        t.setHorizontalHeaderLabels([_col_name(c) for c in range(ncols)])
        for r, row in enumerate(rows):
            for c, val in enumerate(row):
                if val == "" or val is None:
                    continue
                item = QTableWidgetItem(str(val))
                if _is_number(val):
                    item.setTextAlignment(Qt.AlignRight | Qt.AlignVCenter)
                t.setItem(r, c, item)
        t.verticalHeader().setDefaultSectionSize(22)
        if len(rows) <= 300:
            t.resizeColumnsToContents()
            for c in range(ncols):
                t.setColumnWidth(c, min(max(t.columnWidth(c), 60), 420))
        else:
            t.horizontalHeader().setDefaultSectionSize(110)

    def _tab_changed(self, i):
        self._fill(i)
        self.pageChanged.emit(i, max(1, len(self.sheets)))

    def pages(self):
        return max(1, len(self.sheets))

    def page(self):
        return self.tabs.currentIndex()

    def page_label(self):
        if not self.sheets:
            return ""
        return f"{self.sheets[self.page()][0]}   ({self.page() + 1} / {len(self.sheets)})"

    def go(self, i):
        self.tabs.setCurrentIndex(max(0, min(self.pages() - 1, i)))

    def scroll(self, dx, dy):
        t = self.tabs.currentWidget()
        if t is None:
            return
        if dy:
            sb = t.verticalScrollBar()
            sb.setValue(sb.value() + int(dy / 22))
        if dx:
            sb = t.horizontalScrollBar()
            sb.setValue(sb.value() + dx)


def _col_name(c):
    s = ""
    c += 1
    while c:
        c, r = divmod(c - 1, 26)
        s = chr(65 + r) + s
    return s


def _is_number(v):
    try:
        float(str(v).replace(",", ""))
        return True
    except ValueError:
        return False


# ---------------------------------------------------------------- generic info / folders / archives
class InfoViewer(Viewer):
    def __init__(self):
        super().__init__()
        self.setStyleSheet("background:#fafafa;")
        self.icon = QLabel()
        self.icon.setAlignment(Qt.AlignCenter)
        self.icon.setFixedHeight(280)
        self.title = QLabel()
        self.title.setAlignment(Qt.AlignCenter)
        self.title.setWordWrap(True)
        self.title.setStyleSheet("font-size:16pt;font-weight:600;color:#222;")
        self.details = QLabel()
        self.details.setAlignment(Qt.AlignCenter)
        self.details.setStyleSheet("font-size:10.5pt;color:#555;")
        self.listing = QTextEdit()
        self.listing.setReadOnly(True)
        self.listing.setFocusPolicy(Qt.NoFocus)
        self.listing.setFont(mono_font())
        self.listing.setStyleSheet("QTextEdit{background:#fff;border:1px solid #e3e3e3;border-radius:6px;}")
        lay = QVBoxLayout(self)
        lay.setContentsMargins(40, 20, 40, 20)
        lay.addWidget(self.icon)
        lay.addWidget(self.title)
        lay.addWidget(self.details)
        lay.addSpacing(10)
        lay.addWidget(self.listing, 1)
        self.shape = "compact"

    def unload(self):
        self.icon.clear()
        self.listing.clear()

    def load(self, path):
        self.unload()
        st = os.stat(path)
        mtime = time.strftime("%Y-%m-%d %H:%M", time.localtime(st.st_mtime))
        self.title.setText(os.path.basename(path) or path)
        img = shell_image(path, 256)
        if img is not None:
            pm = QPixmap.fromImage(img)
            pm.setDevicePixelRatio(self.devicePixelRatioF())
            self.icon.setPixmap(pm)
        kind = shell_type_name(path)
        lines = []
        if os.path.isdir(path):
            try:
                names = sorted(os.listdir(path), key=str.lower)
            except OSError:
                names = []
            self.details.setText(f"Folder  ·  {len(names):,} items  ·  modified {mtime}")
            self.meta = "Folder"
            for nm in names[:400]:
                full = os.path.join(path, nm)
                if os.path.isdir(full):
                    lines.append(f"📁 {nm}")
                else:
                    try:
                        lines.append(f"   {nm:<60} {convert.human_size(os.path.getsize(full)):>10}")
                    except OSError:
                        lines.append(f"   {nm}")
            if len(names) > 400:
                lines.append(f"… and {len(names) - 400:,} more")
            self.listing.setPlainText("\n".join(lines))
            self.listing.setVisible(True)
            return
        self.details.setText(f"{kind}  ·  {convert.human_size(st.st_size)}  ·  modified {mtime}")
        self.meta = kind
        ext = os.path.splitext(path)[1].lower()
        if ext in (".zip", ".jar", ".whl", ".nupkg", ".xpi", ".cbz", ".epub"):
            try:
                entries, total = convert.zip_listing(path)
                for name, size, dt in entries:
                    lines.append(f"{name:<70} {convert.human_size(size):>10}")
                if total > len(entries):
                    lines.append(f"… and {total - len(entries):,} more")
                self.details.setText(self.details.text() + f"  ·  {total:,} entries")
            except Exception as e:
                lines.append(f"(could not read archive: {e})")
        self.listing.setPlainText("\n".join(lines))
        self.listing.setVisible(bool(lines))

    def scroll(self, dx, dy):
        sb = self.listing.verticalScrollBar()
        sb.setValue(sb.value() + dy)


# ---------------------------------------------------------------- shell helpers (icons / thumbnails / type names)
_shell32 = ctypes.WinDLL("shell32", use_last_error=True)
_gdi32 = ctypes.WinDLL("gdi32", use_last_error=True)
_user32 = ctypes.WinDLL("user32", use_last_error=True)


class _GUID(ctypes.Structure):
    _fields_ = [("Data1", wt.DWORD), ("Data2", wt.WORD), ("Data3", wt.WORD), ("Data4", ctypes.c_ubyte * 8)]

    @classmethod
    def from_str(cls, s):
        s = s.strip("{}")
        p = s.split("-")
        g = cls()
        g.Data1 = int(p[0], 16)
        g.Data2 = int(p[1], 16)
        g.Data3 = int(p[2], 16)
        tail = bytes.fromhex(p[3] + p[4])
        for i in range(8):
            g.Data4[i] = tail[i]
        return g


class _SIZE(ctypes.Structure):
    _fields_ = [("cx", ctypes.c_long), ("cy", ctypes.c_long)]


class _BITMAP(ctypes.Structure):
    _fields_ = [("bmType", ctypes.c_long), ("bmWidth", ctypes.c_long), ("bmHeight", ctypes.c_long),
                ("bmWidthBytes", ctypes.c_long), ("bmPlanes", wt.WORD), ("bmBitsPixel", wt.WORD),
                ("bmBits", ctypes.c_void_p)]


class _BITMAPINFOHEADER(ctypes.Structure):
    _fields_ = [("biSize", wt.DWORD), ("biWidth", ctypes.c_long), ("biHeight", ctypes.c_long),
                ("biPlanes", wt.WORD), ("biBitCount", wt.WORD), ("biCompression", wt.DWORD),
                ("biSizeImage", wt.DWORD), ("biXPelsPerMeter", ctypes.c_long), ("biYPelsPerMeter", ctypes.c_long),
                ("biClrUsed", wt.DWORD), ("biClrImportant", wt.DWORD)]


class _SHFILEINFOW(ctypes.Structure):
    _fields_ = [("hIcon", wt.HICON), ("iIcon", ctypes.c_int), ("dwAttributes", wt.DWORD),
                ("szDisplayName", ctypes.c_wchar * 260), ("szTypeName", ctypes.c_wchar * 80)]


_IID_IShellItemImageFactory = _GUID.from_str("{bcc18b79-ba16-442f-80c4-8a59c30c463b}")


def shell_image(path, size=256):
    """Thumbnail or big icon for any file, via IShellItemImageFactory. Returns QImage or None."""
    try:
        p = ctypes.c_void_p()
        hr = _shell32.SHCreateItemFromParsingName(ctypes.c_wchar_p(path), None,
                                                  ctypes.byref(_IID_IShellItemImageFactory), ctypes.byref(p))
        if hr != 0 or not p:
            return None
        vtbl = ctypes.cast(p, ctypes.POINTER(ctypes.POINTER(ctypes.c_void_p)))[0]
        release = ctypes.WINFUNCTYPE(ctypes.c_ulong, ctypes.c_void_p)(vtbl[2])
        get_image = ctypes.WINFUNCTYPE(ctypes.c_long, ctypes.c_void_p, _SIZE, ctypes.c_int,
                                       ctypes.POINTER(wt.HBITMAP))(vtbl[3])
        hbm = wt.HBITMAP()
        hr = get_image(p, _SIZE(size, size), 0x1, ctypes.byref(hbm))   # SIIGBF_BIGGERSIZEOK
        release(p)
        if hr != 0 or not hbm:
            return None
        return _hbitmap_to_qimage(hbm.value)
    except Exception:
        return None


def _hbitmap_to_qimage(hbm):
    try:
        bm = _BITMAP()
        _gdi32.GetObjectW(wt.HBITMAP(hbm), ctypes.sizeof(bm), ctypes.byref(bm))
        w, h = bm.bmWidth, bm.bmHeight
        if w <= 0 or h <= 0:
            return None
        bmi = _BITMAPINFOHEADER()
        bmi.biSize = ctypes.sizeof(bmi)
        bmi.biWidth, bmi.biHeight = w, -h
        bmi.biPlanes, bmi.biBitCount, bmi.biCompression = 1, 32, 0
        buf = ctypes.create_string_buffer(w * h * 4)
        hdc = _user32.GetDC(None)
        ok = _gdi32.GetDIBits(hdc, wt.HBITMAP(hbm), 0, h, buf, ctypes.byref(bmi), 0)
        _user32.ReleaseDC(None, hdc)
        if not ok:
            return None
        img = QImage(buf.raw, w, h, w * 4, QImage.Format_ARGB32_Premultiplied).copy()
        # Bitmaps without an alpha channel come back with alpha == 0 everywhere; treat as opaque.
        if bm.bmBitsPixel < 32 or not any(buf.raw[3::4]):
            img = QImage(buf.raw, w, h, w * 4, QImage.Format_RGB32).copy()
        return img
    finally:
        _gdi32.DeleteObject(wt.HBITMAP(hbm))


def shell_type_name(path):
    try:
        info = _SHFILEINFOW()
        if _shell32.SHGetFileInfoW(ctypes.c_wchar_p(path), 0, ctypes.byref(info), ctypes.sizeof(info), 0x400):
            return info.szTypeName or "File"
    except Exception:
        pass
    return "File"
