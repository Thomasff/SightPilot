---
name: pdf
description: Read text and tables in PDFs, look at scans, and merge, split, rotate and encrypt PDFs. Use it to read or process PDF files.
license: Apache-2.0, full text in LICENSE.txt
metadata:
  source: Adapted from pdf by Anthropic (https://github.com/anthropics/skills/tree/719bc4d/skills/pdf). Changes by SightPilot - reworded, only the ways with pypdf and pdfplumber kept, scripts, forms, creating PDFs and command-line tools removed, and scans are turned into images to look at.
---

# PDF

Use the Python library `pdfplumber` to read text and tables, and `pypdf` to merge, split and the like. Which Python to use, how to install libraries and how to run code are in the notes on the environment.

## Reading text and tables

```python
import pdfplumber

with pdfplumber.open(r'E:\Files\Contract.pdf') as pdf:
    print(len(pdf.pages), 'pages')
    for page in pdf.pages[:5]:
        print(f'--- Page {page.page_number}')
        print(page.extract_text())
        for table in page.extract_tables():
            for row in table:
                print(row)
```

- If there are many pages, read them in several goes, and say in your answer which page things come from.
- On pages with columns, the text may be out of order. If it doesn't make sense, turn the page into an image and look at it.
- Tables without ruled lines may not be recognized. Try `page.extract_tables({'vertical_strategy': 'text', 'horizontal_strategy': 'text'})`, then check against the original.

## Scans

If nothing or only a few characters come out, it is most likely a scan. Turn the pages you need into images, then look at them with read:

```python
import pdfplumber

with pdfplumber.open(r'E:\Files\Scan.pdf') as pdf:
    pdf.pages[0].to_image(resolution=150).save(r'E:\Files\Scan-page1.png')
```

Save the images in a folder that read can read, and convert only the pages you need. Numbers and names read this way are easy to get wrong. For important ones, say that they were read from an image.

## Merging, splitting, rotating, encrypting

Always save the result as a new file. Don't write back to the file you are reading.

```python
from pypdf import PdfReader, PdfWriter

# Merge
writer = PdfWriter()
for name in [r'E:\Files\a.pdf', r'E:\Files\b.pdf']:
    for page in PdfReader(name).pages:
        writer.add_page(page)
writer.write(r'E:\Files\Merged.pdf')

# Take pages 2 to 4 and turn them 90 degrees clockwise
writer = PdfWriter()
for page in PdfReader(r'E:\Files\a.pdf').pages[1:4]:
    writer.add_page(page).rotate(90)
writer.write(r'E:\Files\a-pages2-4.pdf')
```

- To open a file that has a password: `PdfReader(file, password='password')`. Ask the user for the password, don't guess.
- To set a password: call `writer.encrypt('password to open', algorithm='AES-256')` before writing. This needs `cryptography` installed as well.
- The title and author are in `PdfReader(file).metadata`, which may be `None`.

## Changing the content

PDFs are not suited to changing text directly. First ask whether the original Word or PowerPoint file is still there, then change that one and export it again.
