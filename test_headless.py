import os, sys, time, traceback
os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import glance
from PySide6.QtWidgets import QApplication
from PySide6.QtCore import QTimer, QEventLoop
out = sys.argv[1]
os.makedirs(out, exist_ok=True)
glance.QApplication.setAttribute(glance.Qt.AA_ShareOpenGLContexts)
app = QApplication([])
app.setStyle('Fusion'); app.setPalette(glance.light_palette())
win = glance.PreviewWindow()
win.resize(1100, 760)
win.show()
def spin(ms):
    loop = QEventLoop(); QTimer.singleShot(ms, loop.quit); loop.exec()
fx = os.path.join(os.path.dirname(os.path.abspath(__file__)), "fixtures")
files = sorted(os.listdir(fx)) + ["."]
for f in files:
    p = os.path.join(fx, f)
    t0 = time.perf_counter()
    try:
        win.load(p)
        dt = (time.perf_counter() - t0) * 1000
        spin(900 if win.viewer is win.v_web else 150)
        if win.viewer and win.viewer.pages() > 1:
            win.step_page(1); spin(300)
        win.grab().save(os.path.join(out, f.replace(".", "_") + ".png"))
        print(f"{f:14s} -> {type(win.viewer).__name__:12s} {dt:7.1f} ms  pages={win.viewer.pages() if win.viewer else '-'}  meta={win.viewer.meta if win.viewer else ''}")
    except Exception:
        print(f"{f} FAILED"); traceback.print_exc()
print("done")
app.quit()
