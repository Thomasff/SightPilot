---
name: docx
description: Read, create and change Word documents (.docx), including body text, tables, headers and footers, and formatting. Use it to read or change Word files.
license: MIT, full text in LICENSE.txt
metadata:
  source: Adapted from office in DeepSeek Harness (https://github.com/deepseek-ai/deepseek-harness/tree/e018ed8/packages/skill/skill-office). Changes by SightPilot - reworded, split by file type, its own tools for rendering, converting and recalculating removed, and how to read files and what to do with files that are open added.
---

# Word documents

Use the Python library `python-docx` (1.1 or later). Which Python to use, how to install libraries and how to run code are in the notes on the environment.

## First see whether the file can be changed

- **If the file is open in Word, don't change the file. Change it in that open Word window.** A file with a similar name starting with `~$` in the same folder, or a `PermissionError` when saving, most likely means that it is open. If you can't see the interface, stop and tell the main agent, which will make the changes in the window.
- The old `.doc` format can't be opened. It must first be saved as `.docx` in Word.
- If the user wants this file changed, change the file itself, and declare in run that you will change it, so that it can be backed up and reverted. If they want something new, save it as a new file.

## Reading

`doc.paragraphs` does not include tables. To read text and tables in their original order:

```python
from docx import Document
from docx.table import Table

doc = Document(r'E:\Files\Report.docx')
for block in doc.iter_inner_content():
    if isinstance(block, Table):
        for row in block.rows:
            print(' | '.join(c.text for c in row.cells))
    else:
        print(f'[{block.style.name}] {block.text}')
```

- Headers and footers are in `doc.sections[i].header` and `.footer`.
- Text boxes, footnotes and text newly inserted with Track Changes can't be read this way. If the document has any, say so. Don't treat them as if they weren't there.
- A merged cell appears once at each of its positions.

## Changing

- **Change text in the runs.** Assigning to `paragraph.text` directly loses the formatting inside that paragraph.
- A sentence that looks continuous may be split over several runs. Find the paragraph with `paragraph.text` first, then put the new text into the first run concerned and delete the matching parts from the other runs.
- The font for Chinese text must be set separately. Setting only `run.font.name` has no effect on Chinese:

```python
from docx.oxml.ns import qn

run.font.name = 'Calibri'
run._element.rPr.rFonts.set(qn('w:eastAsia'), 'Microsoft YaHei')
```

- For headings and lists, use the styles already in the document. Don't use bold text and hand-typed numbers instead.

## Checking

After saving, open the file again and read it through to make sure that the changes are there and nothing else changed. Page breaks and layout can't be seen here. When they matter, ask the main agent to open the file in Word and look.
