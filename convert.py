"""File -> HTML / text conversions used by the viewers."""
import base64
import csv
import html
import io
import os
import zipfile

BASE_CSS = """
<style>
  html,body{margin:0;padding:0;background:#ececec;}
  .sheet{background:#fff;max-width:8.5in;margin:24px auto;padding:1in;box-shadow:0 1px 6px rgba(0,0,0,.18);
         font-family:Calibri,'Segoe UI',Arial,sans-serif;font-size:11pt;line-height:1.45;color:#111;}
  .sheet img{max-width:100%;height:auto;}
  .sheet table{border-collapse:collapse;margin:8px 0;}
  .sheet td,.sheet th{border:1px solid #bbb;padding:3px 6px;vertical-align:top;}
  .sheet h1{font-size:20pt}.sheet h2{font-size:16pt}.sheet h3{font-size:13pt}
  .md{font-family:-apple-system,'Segoe UI',Helvetica,Arial,sans-serif;font-size:15px;line-height:1.6;}
  .md pre{background:#f6f8fa;padding:12px;border-radius:6px;overflow:auto;font-size:13px;}
  .md code{font-family:Consolas,'Cascadia Mono',monospace;background:#f0f0f0;padding:1px 4px;border-radius:3px;}
  .md pre code{background:none;padding:0;}
  .md blockquote{border-left:4px solid #ddd;margin:0;padding:0 14px;color:#555;}
  .md table{border-collapse:collapse;}.md td,.md th{border:1px solid #ccc;padding:4px 10px;}
  .md a{color:#0366d6;}
  .md img{max-width:100%;}
</style>
"""


def wrap(body, extra_class=""):
    return f"<!doctype html><html><head><meta charset='utf-8'>{BASE_CSS}</head><body><div class='sheet {extra_class}'>{body}</div></body></html>"


# ---------------------------------------------------------------- text
def read_text(path, limit=2_000_000):
    with open(path, "rb") as f:
        raw = f.read(limit + 1)
    truncated = len(raw) > limit
    raw = raw[:limit]
    for bom, enc in ((b"\xef\xbb\xbf", "utf-8-sig"), (b"\xff\xfe", "utf-16"), (b"\xfe\xff", "utf-16")):
        if raw.startswith(bom):
            return raw.decode(enc, errors="replace"), truncated
    try:
        return raw.decode("utf-8"), truncated
    except UnicodeDecodeError:
        pass
    try:
        from charset_normalizer import from_bytes
        best = from_bytes(raw[:200_000]).best()
        if best is not None:
            return raw.decode(best.encoding, errors="replace"), truncated
    except Exception:
        pass
    return raw.decode("cp1252", errors="replace"), truncated


def looks_like_text(path, probe=8192):
    try:
        with open(path, "rb") as f:
            chunk = f.read(probe)
    except OSError:
        return False
    if not chunk:
        return True
    if b"\x00" in chunk:
        return False
    # mostly printable / whitespace?
    bad = sum(1 for b in chunk if b < 9 or (13 < b < 32))
    return bad / len(chunk) < 0.02


def highlight_html(text, filename):
    """Pygments -> HTML fragment suitable for QTextEdit. Returns None to fall back to plain."""
    try:
        from pygments import highlight
        from pygments.formatters import HtmlFormatter
        from pygments.lexers import TextLexer, get_lexer_for_filename
        try:
            lexer = get_lexer_for_filename(filename, stripnl=False, ensurenl=False)
        except Exception:
            return None
        if isinstance(lexer, TextLexer):
            return None
        fmt = HtmlFormatter(noclasses=True, style="default", nowrap=True, nobackground=True)
        return "<pre style='font-family:inherit'>" + highlight(text, lexer, fmt) + "</pre>"
    except Exception:
        return None


# ---------------------------------------------------------------- markdown
def markdown_html(path):
    import markdown
    text, _ = read_text(path)
    body = markdown.markdown(
        text,
        extensions=["fenced_code", "tables", "sane_lists", "toc", "codehilite", "nl2br"],
        extension_configs={"codehilite": {"noclasses": True, "guess_lang": False}},
    )
    return wrap(body, "md")


# ---------------------------------------------------------------- docx
def docx_html(path):
    import mammoth
    with open(path, "rb") as f:
        result = mammoth.convert_to_html(f)
    return wrap(result.value)


# ---------------------------------------------------------------- xlsx / csv
MAX_ROWS, MAX_COLS = 5000, 256


def xlsx_sheets(path):
    """Returns list of (sheet_name, rows[list[str]])."""
    import openpyxl
    wb = openpyxl.load_workbook(path, read_only=True, data_only=True)
    sheets = []
    try:
        for ws in wb.worksheets:
            rows = []
            for r in ws.iter_rows(min_row=1, max_row=MAX_ROWS, max_col=MAX_COLS, values_only=True):
                rows.append([_cell(v) for v in r])
            # trim trailing empty rows/cols
            while rows and not any(rows[-1]):
                rows.pop()
            width = 0
            for r in rows:
                for i in range(len(r) - 1, -1, -1):
                    if r[i]:
                        width = max(width, i + 1)
                        break
            rows = [r[:width] for r in rows]
            sheets.append((ws.title, rows))
    finally:
        wb.close()
    return sheets


def _cell(v):
    if v is None:
        return ""
    if isinstance(v, float):
        return f"{v:.10g}"
    if hasattr(v, "isoformat"):
        s = v.isoformat(sep=" ") if hasattr(v, "hour") else v.isoformat()
        return s.replace("T", " ").removesuffix(" 00:00:00")
    return str(v)


def csv_sheets(path):
    text, _ = read_text(path, limit=5_000_000)
    sample = text[:20000]
    try:
        dialect = csv.Sniffer().sniff(sample, delimiters=",;\t|")
    except Exception:
        dialect = csv.excel_tab if path.lower().endswith(".tsv") else csv.excel
    rows = []
    for i, r in enumerate(csv.reader(io.StringIO(text), dialect)):
        if i >= MAX_ROWS:
            break
        rows.append(r[:MAX_COLS])
    return [(os.path.basename(path), rows)]


# ---------------------------------------------------------------- pptx
EMU_PER_PX = 9525


def pptx_html(path):
    from pptx import Presentation
    from pptx.enum.shapes import MSO_SHAPE_TYPE
    from pptx.util import Emu

    prs = Presentation(path)
    W, H = prs.slide_width / EMU_PER_PX, prs.slide_height / EMU_PER_PX
    slides_html = []
    for slide in prs.slides:
        bg = "#fff"
        try:
            fill = slide.background.fill
            if fill.type == 1:  # solid
                bg = "#" + str(fill.fore_color.rgb)
        except Exception:
            pass
        parts = []
        for shape in slide.shapes:
            parts.append(_shape_html(shape, MSO_SHAPE_TYPE))
        slides_html.append(f"<div class='slide' style='width:{W}px;height:{H}px;background:{bg}'>{''.join(parts)}</div>")

    n = len(slides_html)
    return _pptx_page(slides_html, n, W, H), W, H


def _pptx_page(slides_html, n, W, H):
    return f"""<!doctype html><html><head><meta charset='utf-8'><style>
html,body{{margin:0;height:100%;background:#3a3a3a;overflow:hidden;font-family:Calibri,'Segoe UI',Arial,sans-serif}}
#stage{{position:absolute;left:0;top:0;transform-origin:0 0}}
.slide{{position:relative;display:none;overflow:hidden;box-shadow:0 2px 14px rgba(0,0,0,.5)}}
.slide.on{{display:block}}
.sh{{position:absolute;box-sizing:border-box;overflow:hidden}}
.sh p{{margin:0;white-space:pre-wrap;word-wrap:break-word}}
.sh img{{width:100%;height:100%;object-fit:fill;display:block}}
.sh table{{border-collapse:collapse;width:100%;height:100%}}
.sh td{{border:1px solid #999;padding:2px 6px;vertical-align:top;font-size:14pt}}
</style></head><body><div id='stage'>{''.join(slides_html)}</div>
<script>
var cur=0,N={n},W={W},H={H};
function fit(){{var s=Math.min(innerWidth/(W+40),innerHeight/(H+40));var st=document.getElementById('stage');
 st.style.transform='translate('+((innerWidth-W*s)/2)+'px,'+((innerHeight-H*s)/2)+'px) scale('+s+')';}}
function glanceGo(i){{if(i<0||i>=N)return cur;var sl=document.querySelectorAll('.slide');sl[cur].classList.remove('on');cur=i;sl[cur].classList.add('on');return cur;}}
addEventListener('resize',fit);fit();glanceGo(0);
</script></body></html>"""


def _shape_html(shape, MSO_SHAPE_TYPE):
    try:
        l, t = shape.left / EMU_PER_PX, shape.top / EMU_PER_PX
        w, h = shape.width / EMU_PER_PX, shape.height / EMU_PER_PX
    except Exception:
        return ""
    style = f"left:{l:.1f}px;top:{t:.1f}px;width:{w:.1f}px;height:{h:.1f}px;"
    rot = getattr(shape, "rotation", 0) or 0
    if rot:
        style += f"transform:rotate({rot}deg);"

    if shape.shape_type == MSO_SHAPE_TYPE.GROUP:
        return "".join(_shape_html(s, MSO_SHAPE_TYPE) for s in shape.shapes)

    if shape.shape_type == MSO_SHAPE_TYPE.PICTURE or hasattr(shape, "image"):
        try:
            img = shape.image
            if len(img.blob) < 8_000_000:
                b64 = base64.b64encode(img.blob).decode()
                return f"<div class='sh' style='{style}'><img src='data:{img.content_type};base64,{b64}'></div>"
        except Exception:
            pass

    # fill / outline of auto shapes
    try:
        fill = shape.fill
        if fill.type == 1:
            style += f"background:#{fill.fore_color.rgb};"
    except Exception:
        pass
    try:
        line = shape.line
        if line.fill.type == 1:
            wpt = (line.width or 12700) / 12700
            style += f"border:{max(wpt, 0.75):.2f}pt solid #{line.color.rgb};"
    except Exception:
        pass
    try:
        if shape.auto_shape_type is not None and "OVAL" in str(shape.auto_shape_type):
            style += "border-radius:50%;"
    except Exception:
        pass

    inner = ""
    if getattr(shape, "has_table", False) and shape.has_table:
        rows = []
        for r in shape.table.rows:
            cells = "".join(f"<td>{html.escape(c.text)}</td>" for c in r.cells)
            rows.append(f"<tr>{cells}</tr>")
        inner = f"<table>{''.join(rows)}</table>"
    elif getattr(shape, "has_text_frame", False) and shape.has_text_frame:
        inner = _text_frame_html(shape)
    if not inner and "background" not in style and "border" not in style:
        return ""
    return f"<div class='sh' style='{style}'>{inner}</div>"


def _text_frame_html(shape):
    tf = shape.text_frame
    is_title = False
    try:
        is_title = shape.is_placeholder and shape.placeholder_format.type in (1, 3, 15)  # TITLE, CENTER_TITLE, VERTICAL_TITLE
    except Exception:
        pass
    default_pt = 40 if is_title else 18
    try:
        anchor = {1: "flex-start", 3: "center", 4: "flex-end"}.get(int(tf.vertical_anchor or 0), "flex-start")
    except Exception:
        anchor = "flex-start"
    paras = []
    for p in tf.paragraphs:
        align = {2: "center", 3: "right", 4: "justify"}.get(p.alignment, "left") if p.alignment is not None else "left"
        indent = 18 * (p.level or 0)
        p_size = None
        try:
            p_size = p.font.size.pt if p.font.size else None
        except Exception:
            pass
        runs = []
        for r in p.runs:
            css = ""
            try:
                size = r.font.size.pt if r.font.size else (p_size or default_pt)
            except Exception:
                size = p_size or default_pt
            css += f"font-size:{size}pt;"
            try:
                if r.font.bold:
                    css += "font-weight:bold;"
                if r.font.italic:
                    css += "font-style:italic;"
                if r.font.underline:
                    css += "text-decoration:underline;"
                if r.font.color and r.font.color.type == 1:
                    css += f"color:#{r.font.color.rgb};"
                if r.font.name:
                    css += f"font-family:'{r.font.name}',Calibri,sans-serif;"
            except Exception:
                pass
            runs.append(f"<span style='{css}'>{html.escape(r.text)}</span>")
        if not runs:
            runs.append(f"<span style='font-size:{p_size or default_pt}pt'>&nbsp;</span>")
        paras.append(f"<p style='text-align:{align};padding-left:{indent}px;line-height:1.2;margin-bottom:4px'>{''.join(runs)}</p>")
    return f"<div style='display:flex;flex-direction:column;justify-content:{anchor};height:100%;padding:5px 7px;box-sizing:border-box'>{''.join(paras)}</div>"


# ---------------------------------------------------------------- misc
def zip_listing(path, limit=500):
    with zipfile.ZipFile(path) as z:
        infos = z.infolist()
        lines = []
        for i in infos[:limit]:
            lines.append((i.filename, i.file_size, i.date_time))
        return lines, len(infos)


def human_size(n):
    for unit in ("B", "KB", "MB", "GB", "TB"):
        if n < 1024 or unit == "TB":
            return f"{n:.0f} {unit}" if unit == "B" else f"{n:.1f} {unit}"
        n /= 1024
    return f"{n} B"
