"""The preinstalled skills with their real libraries. Run with an environment that has them, such as .lab\\env\\skills:
skill_examples.py <folder>          makes documents of our own there and runs every example of the skills on them
skill_examples.py <folder> --make   only makes the documents, for live_jobs.py"""
import pathlib
import re
import subprocess
import sys

SKILLS = pathlib.Path(__file__).resolve().parents[2]/"app/fixtures/skills"


def make(w):
    from docx import Document
    from docx.oxml.ns import qn
    d = Document(); d.sections[0].header.paragraphs[0].text = "内部资料"
    d.add_heading("春游安排", 1); p = d.add_paragraph("集合时间："); r = p.add_run("早上七"); r.bold = True; r2 = p.add_run("点四十"); r2.bold = True; p.add_run("，请准时。")
    t = d.add_table(3, 2); t.style = "Table Grid"
    for i, row in enumerate((("项目", "费用"), ("车费", "120"), ("门票", "80"))):
        for j, x in enumerate(row): t.cell(i, j).text = x
    d.add_paragraph("地点：东门"); d.save(w/"报告.docx")
    from openpyxl import Workbook
    b = Workbook(); s = b.active; s.title = "一月"
    for row in (("商品", "单价", "数量", "金额"), ("本子", 5, 12, "=B2*C2"), ("笔", 2.5, 40, "=B3*C3"), ("合计", None, None, "=SUM(D2:D3)")): s.append(row)
    for c in s["B"][1:3]: c.number_format = "0.00"
    b.create_sheet("说明")["A1"] = "单价含税"; b.save(w/"销售.xlsx")
    from pptx import Presentation
    from pptx.util import Inches
    q = Presentation(); a = q.slides.add_slide(q.slide_layouts[1]); a.shapes.title.text = "季度汇报"; a.placeholders[1].text = "收入 320 万\n支出 210 万"
    a.notes_slide.notes_text_frame.text = "先讲收入"
    c = q.slides.add_slide(q.slide_layouts[5]); c.shapes.title.text = "人员"
    g = c.shapes.add_group_shape(); x = g.shapes.add_textbox(Inches(1), Inches(2), Inches(3), Inches(1)); x.text_frame.text = "组里的字"
    t = c.shapes.add_table(2, 2, Inches(1), Inches(4), Inches(5), Inches(1)).table
    for i, row in enumerate((("部门", "人数"), ("研发", "18"))):
        for j, v in enumerate(row): t.cell(i, j).text = v
    q.save(w/"汇报.pptx")
    from reportlab.pdfgen import canvas
    from reportlab.pdfbase import pdfmetrics
    from reportlab.pdfbase.cidfonts import UnicodeCIDFont
    from reportlab.platypus import Table
    pdfmetrics.registerFont(UnicodeCIDFont("STSong-Light"))
    def pdf(name, pages, table=False):
        k = canvas.Canvas(str(w/name))
        for n, text in enumerate(pages, 1):
            k.setFont("STSong-Light", 14); k.drawString(72, 760, text); k.drawString(72, 730, f"page {n}")
            if table and n == 1:
                t = Table([["item", "price"], ["bus", "120"], ["ticket", "80"]], style=[("GRID", (0, 0), (-1, -1), 1, "black")]); t.wrapOn(k, 400, 400); t.drawOn(k, 72, 600)
            k.showPage()
        k.save()
    pdf("合同.pdf", ["甲方：小河公司。租期到 2027 年 3 月 9 日", "违约金为 4600 元"], True)
    pdf("a.pdf", ["甲一", "甲二", "甲三", "甲四", "甲五"]); pdf("b.pdf", ["乙一"])
    from PIL import Image, ImageDraw, ImageFont
    im = Image.new("RGB", (1240, 1754), "white"); ImageDraw.Draw(im).text((150, 200), "收据  编号 73915\n金额：268 元", font=ImageFont.truetype("msyh.ttc", 48), fill="black", spacing=24); im.save(w/"扫描.pdf", resolution=150)


def examples(w, skills=SKILLS):
    for name in ("docx", "xlsx", "pptx", "pdf"):
        blocks = re.findall(r"```python\n(.*?)```", (skills/name/"SKILL.md").read_text("utf8"), re.S)
        for i, code in enumerate(blocks, 1):
            code = code.replace("E:\\资料", str(w))
            if "run.font.name" in code:   # a piece: needs a run
                code = f"from docx import Document\ndoc = Document(r'{w}\\报告.docx')\nrun = doc.paragraphs[1].runs[0]\n{code}\nprint(run._element.xml[run._element.xml.find('<w:rPr'):][:200])"
            r = subprocess.run([sys.executable, "-X", "utf8", "-c", code], capture_output=True, text=True, encoding="utf8", cwd=w)
            print(f"== {name} 示例 {i}: {'OK' if r.returncode == 0 else 'FAILED'}\n{(r.stdout or '')[:700]}{r.stderr[-600:]}")
    from pypdf import PdfReader, PdfWriter
    print("合并页数", len(PdfReader(w/"合并.pdf").pages), "拆出", [(p.extract_text().split()[0], p.rotation) for p in PdfReader(w/"a-2到4页.pdf").pages])
    x = PdfWriter(clone_from=w/"b.pdf"); x.encrypt("打开密码", algorithm="AES-256"); x.write(w/"锁.pdf")
    print("加密", PdfReader(w/"锁.pdf").is_encrypted, PdfReader(w/"锁.pdf", password="打开密码").pages[0].extract_text()[:4], "| 标题", PdfReader(w/"b.pdf").metadata.title)
    from openpyxl import load_workbook
    print("没算过的公式", load_workbook(w/"销售.xlsx", data_only=True)["一月"]["D4"].value)


if __name__ == "__main__":
    folder = pathlib.Path(sys.argv[1]).resolve()
    folder.mkdir(parents=True, exist_ok=True)
    make(folder)
    if "--make" not in sys.argv:
        examples(folder)
