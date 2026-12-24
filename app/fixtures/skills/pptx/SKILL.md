---
name: pptx
description: 读取、新建、修改 PowerPoint 演示文稿（.pptx），包括文字、表格、图片和备注。要读或改 PPT 文件时用。
license: MIT，全文见 LICENSE.txt
metadata:
  source: 改自 DeepSeek Harness 的 office（https://github.com/deepseek-ai/deepseek-harness/tree/e018ed8/packages/skill/skill-office）。SightPilot 的改动：译成中文，按文件类型分开，去掉它自带的渲染、转换和重算工具，补充了读取和正在打开的文件怎么处理。
---

# PowerPoint 演示文稿

用 Python 库 `python-pptx`。用哪个 Python、怎么装库、怎么运行，看环境说明。

## 先看能不能改文件

- **文件在 PowerPoint 里开着，就不要改文件，要在开着的那个 PowerPoint 窗口里改。** 同一文件夹里有 `~$` 开头的同名文件，或保存时报 `PermissionError`，多半就是开着。你看不到界面时，停下来告诉主 Agent，由它在窗口里改。
- 旧格式 `.ppt` 打不开，要先在 PowerPoint 里另存为 `.pptx`。
- 用户要改这份文件，就改它本身，并在 run 里声明会改它，这样才能备份和撤回。要的是新东西，就另存新文件。

## 读

组合里的形状要逐层进去才看得到：

```python
from pptx import Presentation

def show(shapes, deep=1):
    for s in shapes:
        print('  ' * deep + f'{s.shape_id} {s.name}', s.text_frame.text if s.has_text_frame else '')
        if hasattr(s, 'shapes'):  # 组合
            show(s.shapes, deep + 1)
        elif s.has_table:
            for row in s.table.rows:
                print('  ' * deep + ' | '.join(c.text for c in row.cells))

for i, slide in enumerate(Presentation(r'E:\资料\汇报.pptx').slides, 1):
    print(f'第 {i} 页，版式 {slide.slide_layout.name}')
    show(slide.shapes)
    if slide.has_notes_slide:
        print('  备注：', slide.notes_slide.notes_text_frame.text)
```

图片、图表和 SmartArt 里的内容这样读不到，要说明，或请主 Agent 打开看。

## 改

- **在 run 里改文字。** 直接给 `text_frame.text` 或 `paragraph.text` 赋值，会丢掉各处的格式。
- 新页用文件里已有的版式和占位符，不要在空白页上自己摆文本框。
- **python-pptx 算不出文字有没有超出边框。** 尽量让新文字和原来差不多长。改过的页写明页码，请主 Agent 在 PowerPoint 里打开看有没有超出和重叠。
- `font.name` 只管西文，中文沿用主题字体，一般不用动。

## 检查

保存后重新打开读一遍，确认改到了、页数没变。
