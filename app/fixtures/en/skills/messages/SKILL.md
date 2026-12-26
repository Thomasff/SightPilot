---
name: messages
description: How to operate chat and mail apps (WeChat, QQ, WeCom, DingTalk, Feishu, WhatsApp, Telegram, Discord, Slack, Teams, Outlook, Foxmail) and web chats and web mail in a browser. Read it before you find a person, send messages, pictures or files, write, reply to, forward or recall mail or messages, search chat history, or wait for an answer.
metadata:
  apps: weixin wechat qq wxwork dingtalk feishu whatsapp.root whatsapp telegram discord slack ms-teams outlook olk foxmail
---

Names of buttons and menus are given in English, with the Chinese name in brackets where the app is often used in Chinese. Look for whichever the window shows.

Find the right person
- After you search for a name, wait for the results, then click the item under Contacts (联系人) or Group Chats (群聊) whose name matches exactly. Do not just press enter: the first result is often a web search, chat history or a stranger.
- If several have the same name, or there are only similar ones, list them and let the user choose. Do not open one chat after another to see who it is: the other side may see “Read” (已读).
- Before you type, look at the name at the top of the chat. A name followed by a number of people is a group.

What to write
- If the user gave the exact text, do not change a word. Add no greeting, emoji or signature.
- If the user told you what they mean, turn it into words spoken to the other person: “ask her whether she is coming tomorrow” becomes “Are you coming tomorrow?”. Do not add times, reasons or promises the user did not mention.
- If you are asked to draft it, send a short text once it is written: the popup before sending shows the user the full text. A long message or mail does not fit in the popup, so stop once it is typed in and send it only after the user has read it.

Fill it in
- Text already in the input box is the user's draft. Ask first; do not add to it or clear it.
- Type a message of several lines directly, with this app's key for a new line in "newline"; without it enter is pressed, which would usually send half the message. Take the key from the notes on this app or the hint next to the input box. In the body of a mail enter starts a new line, so leave it out there.
- If neither gives the key, do not try one out in the chat: a wrong one sends the first line. Paste instead: run the command Set-Clipboard -Value 'first line','second line', then click the input box and press ctrl+v. One single-quoted string per line, no double quotes; write every ' ‘ ’ inside a line twice. This replaces what the user has copied.
- Paste files and pictures, without the file dialog: Set-Clipboard -Path 'path1','path2', then click the input box and press ctrl+v. For a picture on a web page, right-click it and choose “Copy image” (复制图片); do not take a screenshot and crop it.
- To @ someone, click them in the list that pops up; typing the name alone does not notify them. Use “@All” (@所有人) only if the user explicitly says so.

Send it
- When the attachments have finished uploading, check the name at the top, the full text and the attachments, then click Send (发送); where there is no such button, press enter. Either way the program shows a popup with the recipient and the full text for the user to confirm, so you need not ask first yourself. If the user says it is the wrong person, go back and find the right chat first; do not just reword it and send again.
- If you do not see the message appear, take a screenshot and look first. Do not send it again.
- The same text to several people: show the user the list of names first, send the first message, then right-click it, choose Forward (转发) and tick all the others at once. If each person gets a different text, write them all first and then send them one by one, looking at the name at the top again each time. Do not create a group for this.

Reply, recall, search
- To answer one message in a group, right-click it and choose Quote (引用) or Reply (回复).
- If something was sent by mistake, choose Recall (撤回). Delete (删除) often removes it only on this side, and after that it can no longer be recalled.
- To find old messages, search for a keyword with the chat's own history search (查找聊天记录). Do not scroll back screen by screen.
- To wait for an answer, wait for the picture to change and frame only the message area; the chat list on the left changes all the time.

Mail
- Click Reply (答复) on the original mail; do not start a new one. Reply all (全部答复) goes to every recipient and everyone in Cc. If the original has more than one recipient and the user did not say who to answer, ask first.
- The suggested recipients include old addresses. Look carefully before you choose.
- If the recipients do not know each other, send to each separately (分别发送) or use Bcc.
- In web mail, while the focus is not in the body, letter keys are commands such as archive and delete. Click the body before you type.
