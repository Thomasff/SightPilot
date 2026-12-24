---
name: docx
description: 读取、新建、修改 Word 文档（.docx），包括正文、表格、页眉页脚和格式。要读或改 Word 文件时用。
license: MIT，全文见 LICENSE.txt
metadata:
  source: 改自 DeepSeek Harness 的 office（https://github.com/deepseek-ai/deepseek-harness/tree/e018ed8/packages/skill/skill-office）。SightPilot 的改动：译成中文，按文件类型分开，去掉它自带的渲染、转换和重算工具，补充了读取和正在打开的文件怎么处理。
---

# Word 文档

用 Python 库 `python-docx`（1.1 以上）。用哪个 Python、怎么装库、怎么运行，看环境说明。

## 先看能不能改文件

- **文件在 Word 里开着，就不要改文件，要在开着的那个 Word 窗口里改。** 同一文件夹里有 `~$` 开头、名字相近的文件，或保存时报 `PermissionError`，多半就是开着。你看不到界面时，停下来告诉主 Agent，由它在窗口里改。
- 旧格式 `.doc` 打不开，要先在 Word 里另存为 `.docx`。
- 用户要改这份文件，就改它本身，并在 run 里声明会改它，这样才能备份和撤回。要的是新东西，就另存新文件。

## 读

`doc.paragraphs` 不含表格。要按原来的顺序读正文和表格：

```python
from docx import Document
from docx.table import Table

doc = Document(r'E:\资料\报告.docx')
for block in doc.iter_inner_content():
    if isinstance(block, Table):
        for row in block.rows:
            print(' | '.join(c.text for c in row.cells))
    else:
        print(f'[{block.style.name}] {block.text}')
```

- 页眉页脚在 `doc.sections[i].header`、`.footer` 里。
- 文本框、脚注，以及修订里新插入的文字，这样读不到。文档里有这些时要说明，不要当作没有。
- 合并的单元格会在每个位置各出现一次。

## 改

- **在 run 里改文字。** 直接给 `paragraph.text` 赋值，会丢掉这一段里各处的格式。
- 看起来连着的一句话可能拆在几个 run 里。先用 `paragraph.text` 找到段落，再把新文字放进第一个有关的 run，删掉其余 run 里对应的部分。
- 中文字体要另外设，只设 `run.font.name` 对中文不起作用：

```python
from docx.oxml.ns import qn

run.font.name = 'Calibri'
run._element.rPr.rFonts.set(qn('w:eastAsia'), '微软雅黑')
```

- 标题、列表用文档里已有的样式，不要用加粗和手打的编号代替。

## 检查

保存后重新打开读一遍，确认改到了、别处没变。分页和排版这里看不出来，需要时请主 Agent 在 Word 里打开看。
