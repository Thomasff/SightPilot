---
name: sheets
description: How to fill in data, write formulas, change formats and check numbers in spreadsheets. For Excel and WPS Spreadsheets, and for web apps in a browser such as Feishu Sheets, Tencent Docs sheets and Google Sheets. Read it whenever the window holds a spreadsheet.
metadata:
  apps: excel et wps:.xls wps:.et wps:.csv wps:工作簿 wps:book1
---

**Find out first, then write**
- Find out all at once: which row has the headers, from which row to which row the data goes, whether the place to write to is empty, whether there is a filter (row numbers with gaps). If there is a filter, be clear whether the user wants to change the visible rows or all of them. For all, clear the filter first and restore it when you are done.
- Settle the whole block of content and its first and last address before you write. What a formula can work out is written as a formula; do not work it out yourself and fill in numbers.

**Which way to take**
- Read and change a file that is open in a window in that window. Do not look for it on the disk, and do not give it to the background: the copy on the disk may be old, and it is in use and cannot be written.
- By command: more than a dozen or so cells, or the same change in several places or sheets.
- By clicking: always for up to ten cells, as a command is not worth it for a few cells, and in Excel, once a command changes something, the user can no longer undo what they did before; things done in two or three steps, such as filling a formula down a column, sorting, find and replace; the user is watching to learn; something has to be selected to show the user. The user can undo these themselves.
- In web apps the content cannot be changed by command, only by clicking.

**Commands: one to read, one to write it all**
```
$ErrorActionPreference='Stop'   # without this line it goes on changing things after an error in the middle
$x=[Runtime.InteropServices.Marshal]::GetActiveObject('Excel.Application')   # WPS Spreadsheets is Ket.Application
$wb=$x.ActiveWorkbook; $ws=$wb.Worksheets.Item('sheet name')
$wb.SaveCopyAs('full path')   # save a copy before changing anything: after a command the user may not be able to undo
$a=New-Object 'object[,]' 50,3   # 50 rows, 3 columns, indexes start at 0; an array read from the sheet starts at 1
$ws.Range('A2:C51').Value2=$a
$ws.Range('D2:D51').Formula='=B2*C2'   # write the whole column at once, row numbers adjust by themselves
```
- run needs cwd, a folder that can be written to; without it nothing is run.
- The first command only reads: print the FullName of the workbook, all sheet names, UsedRange.Address, the headers and the first few rows, and check that it is the file in the window. The second writes all the content you put together in one go; do not write cell by cell.
- Every command that changes something begins with `if($wb.FullName -ne 'what was read before'){throw 'a different file'}`, later corrections too: the user may switch to another file at any time.
- Put formulas and text that contains curly quotes in single quotes. Within double quotes $A$1 is taken as a variable and vanishes, and a “ or ” cuts the string off.
- $v[$i,1] written directly within the brackets of a method is a syntax error; take it out first: $n=$v[$i,1]; [math]::Round($n*1.05,2). $v[$i,1..6] does not work either, take the values one by one. An empty cell is $null, and you cannot call methods on it.
- If you really have to write cell by cell, give the type: .Value2=[double]$n or [string]$t. Otherwise writing text and then a number fails with a conversion error.
- Dates are read as numbers; compare them with today by (Get-Date).Date.ToOADate(). To see how one is displayed, read .Text of a single cell; .Text of a whole block is empty.
- To remove duplicates, sort first and then delete; the one that comes first stays: $m=[Type]::Missing; [void]$r.Sort($ws.Range('D1'),2,$m,$m,1,$m,1,1); [void]$r.RemoveDuplicates(2,1). Here 2 is descending order; the 2 in the last call is the number of the column. If you delete row by row, go from the bottom up, or the row numbers shift.
- Set formats once for the whole block: $r.Borders.LineStyle=1 gives all borders. Do not write them edge by edge or cell by cell.
- Color values are in the order blue, green, red, the reverse of web colors: dark blue #1F3864 is written 0x64381F. Copied as 0x1F3864 it turns brown.
- For codes and ID numbers set NumberFormat of the range to '@' before writing, or leading zeros are lost and long numbers get changed.
- You are connected to the app the user has open: do not start another one with New-Object; do not write Save, Close or Quit, as saving is up to the user; leave switches such as ScreenUpdating alone; get sheets by name, not by ActiveSheet or Selection, as the user may click elsewhere at any time.
- After an error, first read how far the writing got, then add the rest. Do not run the whole command again.
- 0x800401E3 means it did not connect, which is common just after the app was opened: switch to another window with use, switch back and try again. If that does not help, click the interface.

**When clicking, work in blocks too**
- To select a range: type D2:D51 into the box at the top left that shows the address and press enter. If there is none, click the first cell, then hold shift and click the last one.
- To fill a formula down: write the first cell, select the whole stretch starting with it and press ctrl+d.
- To fill a column downwards: select the first cell and type the whole column at once, with "\n" between cells. For a row to the right you cannot use "\n", it would overwrite the rows below: type each cell and press tab once after it, all in one list of actions.
- To fill a whole block in a web app: put the text of the block on the clipboard with the command Set-Clipboard (tabs between cells of a row, a new line for each row), select the top left cell and press ctrl+v.
- The cells of web apps are mostly not in the text of the view: after a click, look at the address box to see which cell is selected; do not count cells in the picture.

**Check**
- If you wrote by command, read back .Text (as it is displayed) of the first row, the last row and the totals, and look for #N/A, #REF! and ####.
- If you did it by clicking, press ctrl+end to see the last row, then select the range you wrote and see whether the count and sum at the bottom are right.
