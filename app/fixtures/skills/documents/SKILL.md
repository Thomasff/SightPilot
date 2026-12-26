---
name: documents
description: 长文档的撰写、排版、批量修改的做法。管 Word、WPS 文字，也管浏览器里打开的飞书文档、腾讯文档、Google 文档等网页版；窗口里是成篇的文字就看。
metadata:
  apps: winword wps:.doc wps:.wps wps:文字文稿
---

- 窗口里开着的文件就在这个窗口里读和改。不要去磁盘上找它，也不要派给后台：磁盘上那份可能是旧的，而且正被占着写不进去。
- 界面上只看得到长文档的一小段。要通读，用命令读 `$d.Content.Text`；网页版用 ctrl+f 跳到要找的字，不要一屏屏翻。
- 统一格式改样式本身（“标题 1”“正文”），一次管全篇，不要逐段刷。段落没套样式的，先套上。
- 改一两处点界面：select 选中原文，再 type 新的。改很多处、插入大段文字用命令：
```
$ErrorActionPreference='Stop'
$w=[Runtime.InteropServices.Marshal]::GetActiveObject('Word.Application')   # WPS 文字是 KWPS.Application
$d=$w.ActiveDocument
$w.UndoRecord.StartCustomRecord('名称')
try { 所有改动 } finally { $w.UndoRecord.EndCustomRecord() }
```
- run 要写 cwd，填一个能写的文件夹，漏了不会执行。
- 这样包起来，这条命令做的，用户按一次 ctrl+z 就能全部撤回。做完告诉他，分了几条命令就要按几次。
- 先读一次 `$d.FullName`，核对就是窗口里这份。凡是会改动的命令，开头都先写 `if($d.FullName -ne '刚才读到的'){throw '换了文件'}`，后来补改的那几条也一样：用户随时可能切到别的文件。不要 New-Object 另开；不写 Save、Close、Quit，存不存由用户定。报 0x800401E3 是没连上，用 use 切到别的窗口再切回来重试一次，还不行就点界面。
- 样式按编号取，中英文版都对：`$d.Styles.Item(-2)` 是标题 1，-3 是标题 2，-1 是正文。
- 颜色的数值按蓝、绿、红排，和网页色号正好反过来：深蓝 #1F3864 写成 0x64381F。照抄成 0x1F3864 会变成棕色。
- 分段用 `('第一段','第二段') -join "`r"`，单引号里的 `r 不起作用。带中文引号的文字用单引号括起来，放在双引号里“”会把字符串截断。
- 替换文字先读全文，认清哪几段该换，再一段段换，免得改到碰巧相同的字：`$r=$d.Paragraphs.Item(6).Range; $r.Find.Execute('旧',$true,$false,$false,$false,$false,$true,0,$false,'新',2)`。参数要写全，返回 True 才是换到了。
- 在最前面加目录：`$d.Range(0,0).InsertBefore("目录`r`r"); $d.Paragraphs.Item(1).Style=-1; $d.Paragraphs.Item(2).Style=-1; $d.Paragraphs.Item(3).Format.PageBreakBefore=-1; $r=$d.Paragraphs.Item(2).Range; [void]$r.MoveEnd(1,-1); [void]$d.TablesOfContents.Add($r,$true,1,3)`。正文从新的一页开始，用的是段前分页，不要插分页符，会多出空段。目录后面自带一个空段，删不掉，也不用管。先套好标题样式再加。
- 按段落编号增删时从后往前做，不然后面的编号会错位。
- 修订开着就让它开着，告诉用户改动都留了痕迹。开着时读出来的文字新旧连在一起（38,00036,000），是正常的。
- 网页版写大段文字直接 type，"\n" 就是分段。搬已有的长文、带格式的内容或表格才用剪贴板，那会换掉用户复制的内容。飞书文档里输入“# ”“- ”会变成标题和列表。
