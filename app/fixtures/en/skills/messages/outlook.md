- This is the classic Outlook and can be operated by commands; the new one (process olk) cannot.
- ctrl+f is forward, not find. Search mail with ctrl+e; find text in an open mail with f4.
- To write several mails, do not click through the interface one by one. Create all the drafts with one command; run needs cwd:
```
$ErrorActionPreference='Stop'
$o=New-Object -ComObject Outlook.Application
foreach($x in @(@('address 1','subject','body','attachment path'),@('address 2','subject','body',''))){$m=$o.CreateItem(0);$m.To=$x[0];$m.Subject=$x[1];$m.Body=$x[2];$m.Save();if($x[3]){[void]$m.Attachments.Add($x[3]);$m.Save()}}
"Mails in Drafts: $($o.Session.GetDefaultFolder(16).Items.Count)"
```
- In commands use only Save() to store drafts, never Send(). When they are ready, ask the user to look at them in “Drafts” (草稿) before they are sent.
- Recall: in the Sent Items folder, double-click the mail to open it (the reading pane is not enough); only then does the ribbon have “Recall This Message” (撤回此邮件). It works only for mail within the same organization that the other side has not read yet. What went outside cannot be recalled: tell the user so plainly and send another mail with the correction.
