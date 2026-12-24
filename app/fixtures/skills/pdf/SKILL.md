---
name: pdf
description: 读取 PDF 的文字和表格，看扫描件，合并、拆分、旋转、加密 PDF。要读或处理 PDF 文件时用。
license: Apache-2.0，全文见 LICENSE.txt
metadata:
  source: 改自 Anthropic 的 pdf（https://github.com/anthropics/skills/tree/719bc4d/skills/pdf）。SightPilot 的改动：译成中文，只保留 pypdf 和 pdfplumber 的写法，去掉脚本、表单、新建和命令行工具，扫描件改为转成图片查看。
---

# PDF

读文字和表格用 Python 库 `pdfplumber`，合并、拆分这类用 `pypdf`。用哪个 Python、怎么装库、怎么运行，看环境说明。

## 读文字和表格

```python
import pdfplumber

with pdfplumber.open(r'E:\资料\合同.pdf') as pdf:
    print('共', len(pdf.pages), '页')
    for page in pdf.pages[:5]:
        print(f'--- 第 {page.page_number} 页')
        print(page.extract_text())
        for table in page.extract_tables():
            for row in table:
                print(row)
```

- 页数多时分几次读，回答里写明出自第几页。
- 分栏的页面，文字顺序可能是乱的。读着不通就转成图片看。
- 没有画线的表格可能认不出来，可以试 `page.extract_tables({'vertical_strategy': 'text', 'horizontal_strategy': 'text'})`，再和原文核对。

## 扫描件

读出来是空的或只有几个字，多半是扫描件。把要看的页转成图片，再用 read 看：

```python
import pdfplumber

with pdfplumber.open(r'E:\资料\扫描.pdf') as pdf:
    pdf.pages[0].to_image(resolution=150).save(r'E:\资料\扫描-第1页.png')
```

图片存在 read 能读到的文件夹里，只转需要的页。这样得到的数字和名字容易看错，重要的要说明是从图片上认的。

## 合并、拆分、旋转、加密

结果都另存新文件，不要写回正在读的那份。

```python
from pypdf import PdfReader, PdfWriter

# 合并
writer = PdfWriter()
for name in [r'E:\资料\a.pdf', r'E:\资料\b.pdf']:
    for page in PdfReader(name).pages:
        writer.add_page(page)
writer.write(r'E:\资料\合并.pdf')

# 取第 2 到 4 页，并顺时针转 90 度
writer = PdfWriter()
for page in PdfReader(r'E:\资料\a.pdf').pages[1:4]:
    writer.add_page(page).rotate(90)
writer.write(r'E:\资料\a-2到4页.pdf')
```

- 打开有密码的文件：`PdfReader(文件, password='密码')`，密码问用户，不要猜。
- 加密码：写出前调用 `writer.encrypt('打开密码', algorithm='AES-256')`，要另装 `cryptography`。
- 标题、作者在 `PdfReader(文件).metadata` 里，可能是 `None`。

## 改内容

PDF 不适合直接改文字。先问有没有原来的 Word、PPT 文件，改那份再导出。
