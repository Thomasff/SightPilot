---
name: pptx
description: Read, create and change PowerPoint presentations (.pptx), including text, tables, pictures and notes. Use it to read or change PowerPoint files.
license: MIT, full text in LICENSE.txt
metadata:
  source: Adapted from office in DeepSeek Harness (https://github.com/deepseek-ai/deepseek-harness/tree/e018ed8/packages/skill/skill-office). Changes by SightPilot - reworded, split by file type, its own tools for rendering, converting and recalculating removed, and how to read files and what to do with files that are open added.
---

# PowerPoint presentations

Use the Python library `python-pptx`. Which Python to use, how to install libraries and how to run code are in the notes on the environment.

## First see whether the file can be changed

- **If the file is open in PowerPoint, don't change the file. Change it in that open PowerPoint window.** A file with the same name starting with `~$` in the same folder, or a `PermissionError` when saving, most likely means that it is open. If you can't see the interface, stop and tell the main agent, which will make the changes in the window.
- The old `.ppt` format can't be opened. It must first be saved as `.pptx` in PowerPoint.
- If the user wants this file changed, change the file itself, and declare in run that you will change it, so that it can be backed up and reverted. If they want something new, save it as a new file.

## Reading

Shapes inside a group are only found by going into it level by level:

```python
from pptx import Presentation

def show(shapes, deep=1):
    for s in shapes:
        print('  ' * deep + f'{s.shape_id} {s.name}', s.text_frame.text if s.has_text_frame else '')
        if hasattr(s, 'shapes'):  # a group
            show(s.shapes, deep + 1)
        elif s.has_table:
            for row in s.table.rows:
                print('  ' * deep + ' | '.join(c.text for c in row.cells))

for i, slide in enumerate(Presentation(r'E:\Files\Report.pptx').slides, 1):
    print(f'Slide {i}, layout {slide.slide_layout.name}')
    show(slide.shapes)
    if slide.has_notes_slide:
        print('  Notes:', slide.notes_slide.notes_text_frame.text)
```

What is inside pictures, charts and SmartArt can't be read this way. Say so, or ask the main agent to open the file and look.

## Changing

- **Change text in the runs.** Assigning to `text_frame.text` or `paragraph.text` directly loses the formatting inside it.
- For new slides, use the layouts and placeholders already in the file. Don't arrange your own text boxes on a blank slide.
- **python-pptx can't tell whether text runs over its box.** Try to keep new text about as long as the old. Give the numbers of the slides you changed, and ask the main agent to open the file in PowerPoint and look for text that runs over or overlaps.
- `font.name` applies only to Latin text. Chinese text keeps the theme font, which usually needs no change.

## Checking

After saving, open the file again and read it through to make sure that the changes are there and the number of slides is the same.
