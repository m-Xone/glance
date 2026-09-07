import os, zipfile
os.chdir(os.path.join(os.path.dirname(os.path.abspath(__file__)), "fixtures"))
# pdf
import fitz
doc = fitz.open()
for i in range(5):
    p = doc.new_page()
    p.insert_text((72, 100), f"Glance test PDF - page {i+1} of 5", fontsize=24)
    p.insert_text((72, 150), "Lorem ipsum dolor sit amet, consectetur adipiscing elit. " * 3, fontsize=11)
    p.draw_rect(fitz.Rect(72, 200, 400, 400), color=(0.2, 0.4, 0.9), width=2)
doc.save("sample.pdf"); doc.close()
# xlsx
import openpyxl, datetime
wb = openpyxl.Workbook(); ws = wb.active; ws.title = "Revenue"
ws.append(["Region", "Q1", "Q2", "Q3", "Q4", "Date"])
for r in range(1, 60): ws.append([f"Region {r}", r*100.5, r*200, r*300, r*400, datetime.date(2026, 1, (r % 28)+1)])
ws2 = wb.create_sheet("Notes"); ws2["A1"] = "Second sheet"; ws2["B2"] = 42
wb.save("sample.xlsx")
# pptx
from pptx import Presentation
from pptx.util import Inches, Pt
prs = Presentation()
for i in range(4):
    s = prs.slides.add_slide(prs.slide_layouts[1])
    s.shapes.title.text = f"Slide {i+1} title"
    body = s.placeholders[1].text_frame; body.text = "First bullet point"
    p = body.add_paragraph(); p.text = "Second, level 1"; p.level = 1
    tb = s.shapes.add_textbox(Inches(1), Inches(5), Inches(4), Inches(1)); tb.text_frame.text = "A free textbox"
    tb.text_frame.paragraphs[0].runs[0].font.size = Pt(14)
prs.save("sample.pptx")
# docx (minimal hand-built)
doc_xml = """<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body>
<w:p><w:pPr><w:pStyle w:val="Heading1"/></w:pPr><w:r><w:t>Glance Word test</w:t></w:r></w:p>
<w:p><w:r><w:t>This is a paragraph with </w:t></w:r><w:r><w:rPr><w:b/></w:rPr><w:t>bold</w:t></w:r><w:r><w:t> text.</w:t></w:r></w:p>
""" + "".join(f"<w:p><w:r><w:t>Paragraph {i}: lorem ipsum dolor sit amet, consectetur adipiscing elit.</w:t></w:r></w:p>" for i in range(40)) + "</w:body></w:document>"
ct = """<?xml version="1.0" encoding="UTF-8"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/></Types>"""
rels = """<?xml version="1.0" encoding="UTF-8"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/></Relationships>"""
with zipfile.ZipFile("sample.docx", "w") as z:
    z.writestr("[Content_Types].xml", ct); z.writestr("_rels/.rels", rels); z.writestr("word/document.xml", doc_xml)
# md, py, html, svg, csv, txt
open("sample.md", "w").write("# Markdown test\n\nSome **bold** and `code`.\n\n- item 1\n- item 2\n\n```python\nprint('hi')\n```\n\n| a | b |\n|---|---|\n| 1 | 2 |\n")
open("sample.py", "w").write("import os\n\ndef main():\n    # comment\n    print('hello', os.name)\n\nif __name__ == '__main__':\n    main()\n")
open("sample.html", "w").write("<html><body><h1 style='color:teal'>HTML preview</h1><p>Works.</p></body></html>")
open("sample.svg", "w").write("<svg xmlns='http://www.w3.org/2000/svg' width='300' height='200'><rect width='300' height='200' fill='#ffcc00'/><circle cx='150' cy='100' r='60' fill='#3366ff'/></svg>")
open("sample.csv", "w").write("name,qty,price\napple,3,1.25\npear,10,0.8\n")
open("sample.txt", "w").write("Plain text file.\n" * 50)
open("sample.bin", "wb").write(bytes(range(256)) * 10)
with zipfile.ZipFile("sample.zip", "w") as z: z.writestr("a/b.txt", "x"); z.writestr("c.txt", "y" * 1000)
from PySide6.QtGui import QImage, QColor, QPainter, QGuiApplication
app = QGuiApplication([])
img = QImage(640, 400, QImage.Format_ARGB32); img.fill(QColor("#88aaff"))
p = QPainter(img); p.setPen(QColor("black")); p.drawText(50, 200, "Glance PNG"); p.end(); img.save("sample.png"); img.save("sample.jpg"); img.save("sample.bmp")
print("fixtures:", sorted(os.listdir(".")))
