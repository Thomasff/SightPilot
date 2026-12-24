- 这是经典版，能用命令操作；新版（进程 olk）不能。
- ctrl+f 是转发，不是查找。搜邮件用 ctrl+e，在打开的邮件里找字用 f4。
- 要写好几封时，不要逐封点界面，用命令一次建好草稿，run 要写 cwd：
```
$ErrorActionPreference='Stop'
$o=New-Object -ComObject Outlook.Application
foreach($x in @(@('地址1','主题','正文','附件路径'),@('地址2','主题','正文',''))){$m=$o.CreateItem(0);$m.To=$x[0];$m.Subject=$x[1];$m.Body=$x[2];$m.Save();if($x[3]){[void]$m.Attachments.Add($x[3]);$m.Save()}}
"草稿箱里共 $($o.Session.GetDefaultFolder(16).Items.Count) 封"
```
- 命令里只用 Save() 存草稿，不要用 Send()。建好后请用户在“草稿”里看过再发。
- 撤回：在已发送文件夹里双击打开那封（只在预览里看不行），功能区才有“撤回此邮件”。只对同一单位、对方还没读的邮件有效；发到外面的撤不回，照实告诉用户，另发一封更正。
