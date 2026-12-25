---
name: shapes
description: How to place shapes, pictures and text on a page for layouts and diagrams. For PowerPoint, WPS Presentation and Visio, and for web apps in a browser such as Canva, Google Slides and Feishu Slides. Read it to draw a diagram, lay out a page or change many pages.
metadata:
  apps: powerpnt wpp visio wps:.ppt wps:.dps wps:演示文稿 wps:presentation
---

**Work it out first, then draw**
- First find out the width and height of the page and where existing content sits. Then set left, top, width, height, color and text for everything you will place. Start only when all of it is worked out; do not draw and shift things as you go. For n items with equal spacing: width of each = (available width - (n-1) × gap) ÷ n.
- If the page already has things of the same kind, follow their size, margins, font size and colors.
- When a card is made of a frame, an icon and text, work out the position of each part anew from the frame. Do not just move the parts along with it, or what was crooked stays crooked.
- Draw from the bottom up: background, large blocks, small parts, text. What is drawn later covers what was drawn earlier.
- For what every page needs (background, logo, footer, one font), change the master, which covers all pages at once. Do not add it page by page.
- Put titles and body text into the placeholders of the layout; do not draw text boxes of your own for them.

**Which way to take**
- Read and change a file that is open in a window in that window. Do not look for it on the disk, and do not give it to the background: the copy on the disk may be old, and it is in use and cannot be written.
- By command: three or more shapes, anything to be aligned or evenly spaced, the same change on several pages, several new pages.
- By clicking: only one or two changes; themes, color schemes, animations and other things chosen by eye; the user is watching to learn; something has to be selected to show the user.
- In web apps the content cannot be changed by command, only by clicking.

**Commands: one to read, one to draw it all**
```
$ErrorActionPreference='Stop'   # without this line it goes on after an error in the middle
$pp=[Runtime.InteropServices.Marshal]::GetActiveObject('PowerPoint.Application')   # WPS Presentation is KWPP.Application
$p=$pp.ActivePresentation; $s=$p.Slides.Item(2)   # all numbering starts at 1
```
- run needs cwd, a folder that can be written to; without it nothing is run.
- The first command only reads: print FullName, the page width and height, and Name, Left, Top, Width, Height and text of every shape on this page, and check that it is the file in the window. The second has the positions you worked out in an array and draws everything in one loop.
- Every command that changes something begins with `if($p.FullName -ne 'what was read before'){throw 'a different file'}`, later corrections too: the user may switch to another file at any time.
- Set Name on every new shape, saying what it is and which number. If the user then says “make the third one red”, you find it by name.
- After an error, first read how far the drawing got, then add the rest. Running the whole command again draws everything twice.
- Put text that contains curly quotes in single quotes; within double quotes a “ or ” cuts the string off.
- You are connected to the app the user has open: do not start another one with New-Object; do not write Save, Close or Quit, as saving is up to the user; get pages by number, not by Selection, as the user may click elsewhere at any time.
- Put everything to be deleted into one command, so that only one popup appears.
- 0x800401E3 means it did not connect, which is common just after the app was opened: switch to another window with use, switch back and try again. If that does not help, click the interface.

**When clicking, work in batches too**
- Finish one item completely (size, fill, border, font), then make the others from it with ctrl+d and change only position and text. Do not start each one from Insert.
- Do not aim for precision while drawing. Select the shape afterwards and enter width, height and position in the panel. In Google Slides that is in “Format options”, in Canva under “Advanced” in “Position” at the top.
- Select several with shift held down, then set size and color for all at once. To line them up or space them evenly, use align and distribute in the align menu; do not move them one by one.

**Check**
- When the drawing is done, take one screenshot of the whole page and look for overlaps, things off the page, text that overflows or wraps badly. If you changed several pages, switch to the slide sorter view and check them all in one picture.
