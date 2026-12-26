---
name: documents
description: How to write, lay out and make bulk changes in long documents. Covers Word and WPS Writer, and also web versions open in the browser, such as Feishu Docs, Tencent Docs and Google Docs. Read it whenever the window holds a full piece of writing.
metadata:
  apps: winword wps:.doc wps:.wps wps:文字文稿
---

- Read and change the file that is open in the window in that same window. Don't look for it on disk, and don't hand it to the background: the copy on disk may be old, and it is in use, so it can't be written.
- The view shows only a small part of a long document. To read it all, run a command that reads `$d.Content.Text`; in web versions, jump to the words you need with ctrl+f. Don't page through screen by screen.
- To make formatting consistent, change the styles themselves (“Heading 1”, “Normal”): that covers the whole document at once. Don't format paragraph by paragraph. If paragraphs have no style applied, apply one first.
- To change one or two places, use the interface: select the original text with select, then type the new text. To change many places or insert a lot of text, use a command:
```
$ErrorActionPreference='Stop'
$w=[Runtime.InteropServices.Marshal]::GetActiveObject('Word.Application')   # KWPS.Application for WPS Writer
$d=$w.ActiveDocument
$w.UndoRecord.StartCustomRecord('name')
try { all changes } finally { $w.UndoRecord.EndCustomRecord() }
```
- run needs cwd: give a folder that can be written to. Without it the command is not run.
- Wrapped like this, everything one command did is undone when the user presses ctrl+z once. Tell them when you are done: they have to press it as many times as there were commands.
- First read `$d.FullName` once and check that it is the document in the window. Every command that changes anything must begin with `if($d.FullName -ne 'what you just read'){throw 'different file'}`, and so must the ones for later corrections: the user may switch to another file at any time. Don't open another instance with New-Object; don't write Save, Close or Quit, whether to save is up to the user. Error 0x800401E3 means it could not connect: switch to another window with use, switch back and try once more. If that fails too, use the interface.
- Get styles by number, which works in every language version: `$d.Styles.Item(-2)` is Heading 1, -3 is Heading 2, -1 is Normal.
- Color values are in the order blue, green, red, the exact reverse of web colors: dark blue #1F3864 is written 0x64381F. Copied as 0x1F3864 it turns brown.
- Separate paragraphs with `('First paragraph','Second paragraph') -join "`r"`; inside single quotes `r does not work. Put text that has curly quotes in single quotes: inside double quotes, “” would cut the string short.
- To replace text, read the whole text first and work out which paragraphs should change, then replace them one by one, so that you don't change words that just happen to be the same: `$r=$d.Paragraphs.Item(6).Range; $r.Find.Execute('old',$true,$false,$false,$false,$false,$true,0,$false,'new',2)`. Give all the arguments. Only a return value of True means it was replaced.
- To add a table of contents at the very beginning: `$d.Range(0,0).InsertBefore("Contents`r`r"); $d.Paragraphs.Item(1).Style=-1; $d.Paragraphs.Item(2).Style=-1; $d.Paragraphs.Item(3).Format.PageBreakBefore=-1; $r=$d.Paragraphs.Item(2).Range; [void]$r.MoveEnd(1,-1); [void]$d.TablesOfContents.Add($r,$true,1,3)`. The body starts on a new page through "Page break before"; don't insert a page break, it would leave an extra empty paragraph. An empty paragraph comes after the table of contents. It can't be deleted, so leave it alone. Apply the heading styles before you add the table.
- When you add or delete paragraphs by number, work from the end to the beginning, or the later numbers will be off.
- If Track Changes is on, leave it on and tell the user that all changes are marked. While it is on, the text you read has old and new run together (38,00036,000). That is normal.
- To write a lot of text in a web version, type it directly; "\n" starts a new paragraph. Use the clipboard only to move long text that already exists, formatted content or tables; it replaces what the user has copied. In Feishu Docs, typing “# ” or “- ” turns into a heading or a list.
