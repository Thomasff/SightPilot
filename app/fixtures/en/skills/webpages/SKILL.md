---
name: webpages
description: Read it when you look things up, compare prices, collect information from several pages, fill in forms, page through lists, download or get pictures in a browser, and also for clients built on web pages, such as Steam. For web versions of documents, mail and chat, also read the guide for that kind of app.
metadata:
  apps: msedge chrome firefox brave opera vivaldi qqbrowser 360se 360chromex steamwebhelper
---

# Web pages

## Choose the route first
- If you can write the address, go there directly with open. Don't click your way down from the home page. To search within a site, search once on the page and see where the search words and the page number are in the address. After that, for other words, another page or another order, change only that part and open it.
- open uses the default browser. If the user is signed in in another browser, press ctrl+t in that window, type the address and press Enter.
- If there are dozens of public pages with the same structure and the user only wants the result, fetch them with a command, `Invoke-WebRequest -UseBasicParsing -Uri address -OutFile file`, then search the files. Try one first. If it doesn't have what you need, or the site asks for verification, go back to the browser. If signing in is needed, the user wants to watch, or there are only a few pages, use the browser from the start.
- Clients such as Steam have no address bar. For prices, descriptions and reviews, open its website in the browser. Use the client only for the user's library, installing and launching.

## Reading long pages
- The view lists only the first 80 lines of the body text, and scrolling down doesn't change that. To find a passage, write ctrl+f, the typing and esc as one list, then use look.
- On pages that load as you scroll, only what has loaded can be read. Scroll far enough first.

## Collecting and comparing
- First decide which columns you need and which sites to look at. On the results page, hold ctrl and click all the items you want to see at once (written as one list), then go through them with ctrl+tab.
- After each page, note one line in say: the value of each column and the address. Once you have everything, write it into the spreadsheet or document in one go.
- When you compare prices, first settle on the same specification and quantity, then look at the price. Note shipping, the price after coupons and the member price separately. Skip anything marked “Ad”.
- In lists, first set the number of items per page to the largest, then page through.

## Filling in forms
- First scroll to the bottom, list the required fields and what is missing, and ask for all of it at once before you start.
- Fill in all the text boxes on one screen with one list. Do dropdowns, and fields that appear only after a choice, one at a time. If a date can be typed, don't page through the calendar.
- Uploading: in the window for choosing a file, type the full path straight into “File name” and press Enter.
- Before submitting, check everything from the top. If the user didn't say to submit, ask first.

## Pictures and downloads
- To get a picture, open the large version first, right-click it, choose “Copy image”, and paste it where it is needed. If a file is wanted, choose “Save image as”. Take a screenshot only if there are no such items.
- After downloading, look in the folder. If it is still .crdownload, the download is not finished. If the browser blocked it, let the user decide whether to keep it.

## Popups and what is up to the user
- Ask the user to do sign-ins, verification codes, payments and agreeing to terms themselves, and use wait until the screen changes. Signing in reloads the page, so sign in first, then fill in or collect.
- For cookie notices, choose “Reject” or “Necessary only”. If a site wants to send notifications or know the location, don't allow it. For other popups that cover the content, try esc first.
- Don't close the user's tabs, and don't open another address in them.
