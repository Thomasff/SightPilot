---
name: xlsx
description: 读取、新建、修改 Excel 工作簿（.xlsx、.xlsm），包括数据、公式和格式。要读或改 Excel 文件时用。
license: MIT，全文见 LICENSE.txt
metadata:
  source: 改自 DeepSeek Harness 的 office（https://github.com/deepseek-ai/deepseek-harness/tree/e018ed8/packages/skill/skill-office）。SightPilot 的改动：译成中文，按文件类型分开，去掉它自带的渲染、转换和重算工具，补充了读取和正在打开的文件怎么处理。
---

# Excel 工作簿

用 Python 库 `openpyxl`。用哪个 Python、怎么装库、怎么运行，看环境说明。

## 先看能不能改文件

- **文件在 Excel 里开着，就不要改文件，要在开着的那个 Excel 窗口里改。** 同一文件夹里有 `~$` 开头的同名文件，或保存时报 `PermissionError`，多半就是开着。你看不到界面时，停下来告诉主 Agent，由它在窗口里改。
- **有形状、文本框的不要用 openpyxl 存回去，** 它们会丢，图表的样式也可能变。这类文件在 Excel 界面里改。
- 旧格式 `.xls` 打不开，要先在 Excel 里另存为 `.xlsx`。
- 用户要改这份文件，就改它本身，并在 run 里声明会改它，这样才能备份和撤回。要的是新东西，就另存新文件。

## 读

```python
from openpyxl import load_workbook

wb = load_workbook(r'E:\资料\销售.xlsx', data_only=True, read_only=True)
for ws in wb:
    print(ws.title, ws.max_row, ws.max_column)
    for row in ws.iter_rows(max_row=20, values_only=True):
        print(row)
```

- `data_only=True` 读到的是 Excel 上次保存时算好的结果，不加则读到公式。**有公式却读到 `None`，说明还没有算过，不是空的。**
- 先看有哪些工作表、多少行、表头在哪，再按需要读。要统计就在代码里算，不要把整张表打印出来。

## 改

- 改的时候不要加 `data_only` 和 `read_only`：前者一保存，公式就全变成数值。
- `.xlsm` 要加 `keep_vba=True`，否则宏会丢。
- **openpyxl 只写公式，不计算结果。** 用户马上要看结果时，请主 Agent 在 Excel 里打开并保存一次。不要自己算好数值填进去代替公式，除非用户要的就是数值。
- 插入、删除行列时，别处公式里的引用不会跟着变，要自己改对，或在 Excel 界面里做。
- 不要用 pandas 的 `to_excel` 写回已有的工作簿，其他工作表、公式和格式都会丢。
- 新加的行照着相邻的行设数字格式、字体和边框。日期写成日期，数字写成数字，不要写成文字。

## 检查

保存后重新打开，核对改到的单元格、工作表数量和公式。
