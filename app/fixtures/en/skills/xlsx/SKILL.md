---
name: xlsx
description: Read, create and change Excel workbooks (.xlsx, .xlsm), including data, formulas and formatting. Use it to read or change Excel files.
license: MIT, full text in LICENSE.txt
metadata:
  source: Adapted from office in DeepSeek Harness (https://github.com/deepseek-ai/deepseek-harness/tree/e018ed8/packages/skill/skill-office). Changes by SightPilot - reworded, split by file type, its own tools for rendering, converting and recalculating removed, and how to read files and what to do with files that are open added.
---

# Excel workbooks

Use the Python library `openpyxl`. Which Python to use, how to install libraries and how to run code are in the notes on the environment.

## First see whether the file can be changed

- **If the file is open in Excel, don't change the file. Change it in that open Excel window.** A file with the same name starting with `~$` in the same folder, or a `PermissionError` when saving, most likely means that it is open. If you can't see the interface, stop and tell the main agent, which will make the changes in the window.
- **Don't save files with shapes or text boxes through openpyxl:** those get lost, and the look of charts may change too. Change such files in the Excel interface.
- The old `.xls` format can't be opened. It must first be saved as `.xlsx` in Excel.
- If the user wants this file changed, change the file itself, and declare in run that you will change it, so that it can be backed up and reverted. If they want something new, save it as a new file.

## Reading

```python
from openpyxl import load_workbook

wb = load_workbook(r'E:\Files\Sales.xlsx', data_only=True, read_only=True)
for ws in wb:
    print(ws.title, ws.max_row, ws.max_column)
    for row in ws.iter_rows(max_row=20, values_only=True):
        print(row)
```

- With `data_only=True` you get the results as they were when Excel last saved the file, without it the formulas. **If there is a formula but you read `None`, it has not been calculated yet. It is not empty.**
- First see which sheets there are, how many rows, and where the header row is, then read what you need. For totals and statistics, calculate in the code. Don't print the whole sheet.

## Changing

- When you change a file, don't use `data_only` or `read_only`: with the first, saving turns every formula into a plain value.
- `.xlsm` needs `keep_vba=True`, or the macros are lost.
- **openpyxl only writes formulas, it does not calculate them.** If the user wants to see the results right away, ask the main agent to open the file in Excel and save it once. Don't calculate the values yourself and fill them in instead of formulas, unless plain values are what the user wants.
- When you insert or delete rows or columns, references in formulas elsewhere don't follow. Correct them yourself, or do it in the Excel interface.
- Don't write back to an existing workbook with pandas `to_excel`: the other sheets, the formulas and the formatting are all lost.
- Give new rows the number format, font and borders of the rows next to them. Write dates as dates and numbers as numbers, not as text.

## Checking

After saving, open the file again and check the cells you changed, the number of sheets and the formulas.
