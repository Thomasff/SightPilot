"""Run correction items on real Excel / PowerPoint test files with the fast/slow controller in correction/core.py.

Drives the real desktop: needs an idle computer (see AGENTS.md). A status lamp shows red while it runs.
Default prints the job list. --make rebuilds the test files; --mock checks the plumbing; --run calls DeepSeek Flash.
Marks from the model are drawn by the overlay (Mark.cs); its show/gone events are logged with each trial.
Trials run one at a time.
Raw output goes to .lab/runs/office-*/.
"""
import argparse
import asyncio
from concurrent.futures import ThreadPoolExecutor, wait
from datetime import datetime
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import threading
import time

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent/"correction"))
sys.path.insert(0, str(HERE.parent/"real"))
import run as real  # noqa: E402
import core  # noqa: E402
from core import Session  # noqa: E402
import edge  # noqa: E402
import desk  # noqa: E402
import hands as H  # noqa: E402
import pixels  # noqa: E402
import until  # noqa: E402
from user_hands import UserHands  # noqa: E402
import view as V  # noqa: E402
from validate_office import COLORS  # noqa: E402

ACTIONS_DOC = """{"do":"click","target":"名称","in":"所在区域","nth":2} 点击按钮、选项卡、菜单项、列表项或单元格（如 "D3"）。in、nth 可选：同名时 in 填上层区域的名称，仍分不开时 nth 填第几个。"right":true 为右键，打开右键菜单；"with":"ctrl" 或 "shift" 为按住它点击，用来多选、连选
{"do":"double","target":"名称","in":"所在区域","nth":2} 双击，例如进入文本框编辑文字
{"do":"scroll","target":"名称","dir":"down","times":3} 鼠标移到控件上转滚轮。dir 为 up、down、left、right，times 是格数（默认 3，最多 20）；"with":"ctrl" 一般是缩放。翻页键只滚动有焦点的区域，要滚动别处用它
{"do":"hover","target":"名称"} 鼠标移到控件上停约 1 秒，看提示文字，或打开移上去才出现的菜单
{"do":"select","target":"文本控件名称","text":"要选中的原文","nth":2} 在编辑器、文本框、编辑栏里选中这段文字，之后 type 会直接替换它，不用方向键找位置。nth 可选，文字在控件里出现多次时指明第几处。只改单元格内容的一部分时，选中单元格后在“编辑栏”里选
{"do":"type","text":"..."} 在当前焦点处输入文字；选中单元格后输入会替换原内容，"\\n" 表示回车
{"do":"key","keys":"down","times":3} 按键或快捷键，如 enter、esc、delete、ctrl+a、ctrl+z；times 可选，连按几次（最多 20）
有焦点的文本控件按行显示，“3| ”是行号，▌是光标，【】是已选中的文字；行号、▌、【】都不是文字内容。名称必须逐字取自界面。能直接填数值的就填数值，不要拖动，也不要用方向键一格格挪。nth 从上到下数同名项：写了 in 就只数这个区域里的，没写就数整个界面的。
发送、删除、关闭、关机、运行、安装，以及在终端里回车执行命令，执行前会弹窗请用户确认；聊天和邮件软件里按回车发出去也会弹窗，写明发给谁和全文。任务用不到就不要做。
{"do":"rule","what":"不许发送消息","names":["发送"],"keys":["enter"],"app":"微信","then":"block"} 用户说今后不许做或要先问的事时，记成规则，由执行器照办。names 是控件名里的词，keys 是快捷键，至少写一个；按键的含义要你列全，例如聊天软件里回车也会发送。app 可选，只对标题含它的窗口生效。then 为 "block"（拦下，默认）或 "ask"（弹窗问用户）
{"do":"rule","drop":2} 删掉第 2 条规则，会弹窗请用户确认"""
VERBS = {"click": ("target",), "double": ("target",), "select": ("target", "text"), "type": ("text",), "key": ("keys",)}
# Several windows, offered only when the executor is given more than one.
WINDOWS_DOC = """
{"do":"use","window":"窗口标题里的文字"} 切换到“窗口：”清单里的另一个窗口，之后界面、截图和点击都对着它。要看或操作别的窗口，先切换过去"""
# File and command tools (experiments/tools/tools.py), offered only when the executor is given them.
TOOLS_DOC = """
文件与命令工具，{where}
{"do":"read","path":"完整路径","start":1,"end":80} 读文本文件，返回带行号的内容（“3| ”是行号，不是内容）；start、end 可选。也能看图片文件，图会附上
{"do":"list","path":"目录或通配符"} 列出目录，或按 * 和 ** 通配符找文件
{"do":"search","path":"目录、文件或通配符","text":"要找的文字"} 在文件内容里找，返回文件、行号和那一行；加 "regex":true 按正则找
{"do":"write","path":"完整路径","content":"..."} 新建文件（缺的上级目录会自动建好）或整体覆写；覆写前要完整 read 过
{"do":"edit","path":"完整路径","old":"原文","new":"新文"} 把文件里唯一的一段原文换成新文，原文逐字取自 read 的结果。同样的内容要全部换掉时加 "all":true
{"do":"restore","path":"完整路径"} 把文件恢复到你或后台最近一次修改之前。用户说“刚才改的不要了”就用它，不要凭记忆改回去；再用一次可以撤回更早的那次。不知道是哪个文件就问，不要在电脑里翻找
{run}
只读、不能写的位置：{protected}
改文件内容优先用文件工具，比在界面里编辑可靠；界面操作留给不是文件的内容。工具的结果用户看不到，用户要的结论要用 mark 告诉用户。
记忆目录 M = {home}，文件就是记忆，格式自定。M 只是简写，用工具时写完整路径。记忆共有这几种：
- 偏好：M\\偏好.md，不限软件的偏好、称呼、联系人，正文每次都给你；
- 流程：M\\flows\\ 下一个流程一个文件，可跨软件，用户说出流程名或做同类任务时照着做；
- 软件记忆：M\\apps\\<软件名>\\ 下，只和某个软件有关的偏好、规则说明、称呼、联系人和操作经验，软件名见“软件：”，该软件出现时给你它的索引，文件名带“必读”的要先 read 再操作；
- 规则：M\\rules\\，只能用 rule 动作改；
- 提案：M\\提案\\，任务结束复盘时你提议、等用户确认的记忆，由客户端处理，不要读写。
索引只显示首行（自记的经验每条一行），所以首行写成 30 字以内的标题，点明讲什么、何时用；具体内容从第二行起写。用户明确要你记住的，任务中直接写到对应位置，写入前会弹窗请用户确认；用户没这么说的，哪怕看出以后用得上，任务中也不要写记忆文件，任务结束后会让你复盘，到时再提。相关任务开始时先看看相关记忆。要交给别的 Agent 的工作，先问用户放在哪个目录（须是上面能写的目录），写成文件后告诉用户。不确定就问用户，不要乱做。
现有记忆（文件和首行，正文需要时再 read）：
{index}"""
WHERE_DOC = "只能用于这些目录：{roots}"
RUN_DOC = """{"do":"run","command":"PowerShell 语句","cwd":"工作目录"} 执行命令，每次都要用户确认；用户要求运行或检查时可用。command 本身就在 PowerShell 里执行，不要再套一层 powershell -Command"""
# Asked once the task has ended (core.Session.review), only with a memory folder.
REVIEW_DOC = r"""【复盘】任务已结束，不再操作界面。回顾这次任务，找出以后用得上、但还没记下的东西，只输出一个 JSON 对象：
{"items":[{"kind":"经验|偏好|流程|软件","path":"相对 M 的文件路径","text":"要写的内容","why":"从这次的哪件事得出"}]}，没有就 {"items":[]}。
- 经验：操作某个软件时试错才找到的做法。只记换一个新会话从头来还会再犯、能给下次操作带来有用信息的，比如某功能藏在哪个菜单、某步之前要先做什么。一次就顺利做成的、只和这次数据有关的不记。经验直接写入，不问用户，path 在 apps\<软件名>\ 下。
- 这两样不记，哪怕是试错才知道的：被安全限制、规则或用户拦下的事，以及换个写法或走别的路绕过去的办法；这台电脑装没装某个软件、某个命令能不能用，这些以后会变，由此才用的替代办法也不记。
- 偏好、流程、软件（某个软件的偏好、规则说明、称呼、联系人）：用户没说要记、但从这次看得出以后用得上的，比如用户改口纠正了同一类做法。这些写成提案，等用户确认；path 是确认后要放的位置。
- 用户已让你记住并且已经写好的，不要重复。拿不准值不值得记的，不记。
- 一条只讲一件事，几件事分成几条。text 的首行是标题，30 字以内，点明讲什么、何时用；做法和细节从第二行起写，不要挤进标题。例如 "text":"筛选后粘贴：隐藏的行也会被改\n- 先按 alt+; 只选可见单元格，再粘贴。\n- 拿不准就先清除筛选，做完再恢复。"
- 只看这次任务，“之前的记录”里的事已经复盘过。下面列出的记忆里已经有的，不要换个说法再写。
- path 是已有文件时，text 追加到末尾。软件名照下面列出的写（是进程名，不是窗口标题）。
这次用到的软件和现有记忆：
"""
KINDS = {"经验", "偏好", "流程", "软件"}
PROPOSALS = "提案"   # under the memory folder: proposals wait here for the user; the client files them

# Screenshots, offered unless the executor is built with vision=False.
VISION_DOC = """
看截图：无障碍树是主要依据，有名称的控件按名称操作，比按坐标可靠。截图用来看树里没有或看不出的东西：画布、图片、图表等自绘内容，格式、颜色、布局等视觉效果，或拿不准界面现在什么样。
每张截图有编号，结果里写明“图 N”、范围和宽高。图 N 是那次截到的画面，不是现在的界面。坐标是那张图上的像素位置，左上角 0,0；带坐标的动作都要用 "img" 写明是在哪张图上量的。
{"do":"look"} 截当前窗口，连同它弹出的菜单和对话框，超出窗口的部分也在图上，其余空处是灰色
{"do":"look","img":2,"box":[x1,y1,x2,y2]} 把图 2 里这块区域按原分辨率重截，看小目标、小字
{"do":"look","screen":true} 截整个屏幕，会拍到别的窗口，要用户同意
look 可加 "detail" 选清晰度，越清楚越占用量："low" 看布局、确认有没有变化，大按钮、大色块也能在 low 图上量坐标；"mid"（默认）认一般的按钮和文字；"high" 看小字、密集的图标，或目标在图上不到约 20 像素见方
{"do":"click_at","name":"发送按钮","img":2,"x":500,"y":300} 点击图 2 上的这个位置，"double":true 为双击，"right"、"with" 同 click。name 写你要点的是什么
{aim}scroll、hover 也可以用 "img","x","y" 代替 target，指图上的位置
{"do":"drag","name":"把圆拖到右上角","img":2,"from":[x1,y1],"to":[x2,y2]} 按住左键从 from 拖到 to：移动图形、拖控制点改大小、拖滑块、框选、画线。"with":"shift" 等为按住它拖。name 写拖的是什么、拖到哪
任何动作都可加 "check"：动作做完后附一张当前窗口的截图，按你 say 里说的核对。true 用 mid，也可直接写 "low" 或 "high"。效果在图上太小看不清时，再自己 look 放大。上次看图之后什么都没变，就不用再截；放大过还看不准，就换个不用在图上量位置的办法。位置要求精确或难撤销的操作要加 check
在截图上指给用户看：mark 用 "img" 加 "box":[x1,y1,x2,y2] 代替 target；几个候选拿不准用户指哪个时，用 "boxes":[[...],[...]]，屏幕上按 1、2、3 编号，问用户选哪个。拿不准不要猜着点。
界面几乎没有内容的窗口（画布、自绘界面）里，本地程序会比对动作前后窗口的像素，在结果里写“画面：”哪几块变了、变了多少、本地文字识别在那里认出的字，等画面停住才返回；还在动（动画、视频）就写“仍在变化”。click_at 的结果里写点位上认出的字，drag 写起点和终点的字。这些都是本地粗算，不附图、不花你的用量：只说明哪里变了，不说明变得对不对，小字、图标可能认错或认不出。变化和预期一致就接着做；没变化、变化很小、位置不对，或要看清效果时，自己 look。"""
# Waiting on a condition (see until.py); core.Session takes it as its own action, never in a list.
UNTIL_DOC = """
等一件事发生：等用户落子或操作、等对方回应、等安装下载完成、盯着有没有报错，用带 "until" 的 wait。本地程序替你盯着，等的时候不花你的用量；等到了、超时、这个软件弹出新窗口，都会附上现在的截图叫你。不要反复 look 来等。
{"do":"wait","until":"change","max":600} 等画面变了并停住，等用户或对方走一步用它就够。和你上次看到的画面比，所以你看完之后马上发生的变化也算。进度条、计时这类中途一直在变的不要用它，每变一下都会叫醒你，用下面两种
{"do":"wait","until":"text","text":"安装完成","max":600} 等这段文字出现；"until":"gone" 是等它消失。只写你有把握的短字词。结局不止一种时 text 写成列表，出现任一个就叫你，如等安装写 ["完成","失败","错误"]，别只等成功那一种
{"do":"wait","until":"ask","ask":"轮到黑方走了吗","max":600} 画面变了就另请一个模型看之前和现在两张图回答，“是”才叫你。它不知道任务，问题要单看图就能答是或否。每问一次都花用量，前两种能判断就不用它
{"do":"wait","until":"password"} 等用户输完密码。密码都由用户自己输，你不输、不问，用户说过的也不在 mark 里写出来：先点到密码框，用 mark 请用户输，同一次的 act 写它。焦点离开密码框就叫你，接着做后面的
前三种可以加 "img":2,"box":[x1,y1,x2,y2] 只盯图 2 上的这块区域，避开时钟、广告、动画；要把可能变的地方都框进去，不写就盯整个窗口。"still":3 是停住多少秒才算变完（默认 0.5，ask 是 1），中途会停顿的动画写长些。max 是最多等的秒数（默认 300，最多 1800）
- 要单独用，不放进动作列表：先做完你的动作，看到结果再等。对方可能已经回应了，先看结果里的画面。
- 等的时候用户可以随便用电脑，不算接管。用户没说要等、也没有要等的事，就不要等。
- 等到以后由慢层接着做；计划照旧时可以只写下一个动作。
- 用户想学、要自己点时，不替他点，一次只教一处：mark 圈出现在该点的那一项，同一次的 act 写 {"do":"wait","until":"change"}。他一点你就会被叫醒，接着圈下一处，所以不要请他点完告诉你。画面变了但还没点，或点错了，就重新圈、再等。都点完了，用 mark 说一句做成了什么，act 为 null、plan 写 []。"""
AIM_DOC = ('click_at、drag 之前，本地程序在截图上标出点位（drag 标出起点、终点和路线），另请一个不看任务的模型核对是不是 '
           'name 写的东西和位置，对上才做；对不上就不做，附图告诉你落在什么上。所以 name 写在坐标前面，先写清是哪一个、拖到哪，再量坐标，比如'
           '“第二行第三格”“工具栏第 3 个图标”“在第二行第三格里画圆”\n')
VISION_VERBS = {"look", "click_at"}
# Pointer actions without a click: at a named control, or at a point on a picture. drag only on pictures.
POINTER_VERBS = {"scroll", "hover", "drag"}
# What several steps in one reply may hold (see core.Session.execute_list): input to the window as it is now.
BATCH_VERBS = {"click", "double", "select", "type", "key", "click_at", *POINTER_VERBS}
MOD_KEYS = ("ctrl", "shift", "alt")
DIRS = {"up": "向上", "down": "向下", "left": "向左", "right": "向右"}
SCROLL_TIMES = 3
HOVER_S = 1.0   # tooltips show after about half a second
# Dropping onto these deletes what is dropped.
TRASH = re.compile(r"回收站|废纸篓|recycle bin|trash", re.I)
# Longest side sent per level: ~180/390/920 tokens on Flash, which scales anything larger down anyway.
DETAIL = {"low": 512, "mid": 1024, "high": 1600}
LATE_S = 0.6       # a menu opened by the step before gets this long to show its items
MENU_S = 0.3       # PowerPoint ignored clicks on a menu's items for about 0.35 s after it came up
LOOKS_KEPT = 6     # raw frames of the latest looks, to tell when another would show nothing new
MIN_ZOOM = 120     # a zoomed region is at least this many screen pixels on each side
# Aiming a click: in past canvas runs points read off a mid picture were within 4 of its pixels of the target, but the
# misses that mattered were a whole grid cell off. So the whole window comes with the close-up, both marked. Shown the
# marked pictures in the task, the model described the cross as where it meant to click (third column, on the second);
# asked alone, without the task, it named the column right 20 times in 20. So a separate call judges. Left to ask for
# it, the model never did: it does not know when it has the wrong cell. So every click by picture is judged.
AIM = True         # experiments switch it off to compare
AIM_HALF = 60      # half side of the close-up, in pixels of the picture the point was read off; at most 256 on screen
# After moving the pointer there: buttons that show under the pointer are drawn within a frame or two (a fade may be
# half way, still recognisable). Kept short: the longer the wait, the more the screen may change before the click.
AIM_WAIT = 0.05
AIM_CORE = 12      # half side, in screen pixels, of what must not change between the aim and the click
# The same words lead every ask, ahead of the pictures and the name, so the provider can cache them. DeepSeek caches
# whole 128-token blocks: at 86 tokens nothing was cached, so the cross is described until it is past 128.
AIM_ASK = """下面图 1 是一个软件窗口，图 2 是它的一部分放大。两张图上的黑白十字标的是同一个点，是准备点击的位置。十字由上下左右四段黑边白芯的短线组成，中间留空不遮挡，留空处的正中就是点击点；十字是后来画上去的，不是软件界面的一部分。图 1 上的十字较小，先找到它；图 2 按原比例放大，没有变形。
先看十字落在什么上：是哪个东西，在第几行第几个，左右挨着什么。再判断它是不是准备点击的东西。
只输出一个 JSON：{"on":"十字落在什么上","match":true 或 false}"""
AIM_NAME = "准备点击的是：“{name}”。"
# The same for a drag, past 128 tokens on its own: both ends and the line between them are marked.
AIM_DRAG_ASK = """下面图 1 是一个软件窗口，图 2 是它的一部分放大。两张图上画的是同一次准备做的拖动：在起点十字处按住左键，沿黑白线拖到带箭头的终点十字处松开。十字由上下左右四段黑边白芯的短线组成，中间留空不遮挡，留空处的正中就是那个点；十字和线是后来画上去的，不是软件界面的一部分。画矩形、椭圆这类形状时，起点和终点是形状外框的两个对角。
先分别看起点和终点落在什么上：是哪个东西，在第几行第几个，左右挨着什么。再判断这次拖动是不是准备做的事。
只输出一个 JSON：{"from":"起点落在什么上","to":"终点落在什么上","match":true 或 false}"""
AIM_DRAG_NAME = "准备做的拖动是：“{name}”。"


# Before a message goes out the user is told whom it goes to and what it says. The task's model cannot be asked for that:
# in the wrong chat it would still name the one it meant. So another one reads it off the window, without the task. On
# drawn chats at the high level 52 of 54 names were read to the letter, at mid 44: look-alikes such as 陈浩 and 陈洁.
SEND_ASK = """下面是一个软件窗口的截图，接下来准备在这个窗口里做一步操作。判断做了这一步，会不会把内容发给别人，比如发出聊天消息、评论或邮件。在搜索框里按回车、打开一个会话、在邮件正文里换行，都没有发出去。输入框空着，也发不出去。
会发出去的，照图写清楚发给谁、发什么：
- to 是收到的人或群。聊天看聊天区最上面的名字，逐字照抄，不看左边的会话列表；邮件和转发把每个收件人都写上。
- text 是这一步要发出的文字，从输入框里逐字抄全，原来就在里面的也算，不要抄已经发出的消息。邮件先写主题。超过 500 字只抄开头，并把 cut 写成 true；输入框里没显示全的，cut 也写 true。
- files 是一起发出的文件、图片的名称。
看不清的写 null，不要猜。
只输出一个 JSON：{"sends":true 或 false,"to":["名字"],"text":"文字","files":["名称"],"cut":true 或 false}"""
SEND_STEP = "{before}准备做的操作是：{step}。"
SEND_READ_S = 15   # it takes less than a second as a rule
DRAWN_S = 0.2      # until text just typed can be seen


async def prime(model):
    """Send the judge's fixed words once as text: requests with pictures are read from the cache but do not write their
    text to it (measured on DeepSeek), so without this no judge call ever hits."""
    for ask in (AIM_ASK, AIM_DRAG_ASK, until.ASK):
        await model([dict(role="user", content=ask)], "off")
# Windows read mostly through pictures: those whose view is nearly empty, and apps known to draw their own canvas.
# Coming back to one after work elsewhere, the use result carries a fresh picture: a newest picture 2k tokens back
# already misled the model, and one picture at the switch fixed it (C2f). The app list is a first guess.
# Ways a view gets written into the trunk, counted per trial.
VIEW_KINDS = dict(full=r"当前界面：界面 \d+$", delta=r"当前界面：界面 \d+：界面 \d+ 按", same=r"当前界面：界面 \d+：与界面",
                  auto_pic=r"离开期间别处有改动")
SPARSE_LINES = 15
PICTURE_APPS = {"photoshop", "illustrator", "acad", "blender", "mspaint"}
# In those windows pixels stand in for the view (see pixels.py): settle waits for them to stop, the result tells where
# they changed and the text there, and a click by coordinates is checked against the text under the point.
AROUND = (120, 24)   # half width and height, in screen pixels, of the region read around a click point
TOUCHES_READ = 8     # of the user's clicks, the latest this many are read from the picture, within TOUCH_READ_S
TOUCH_READ_S = 2
PEEK_S = 0.3         # after a touch of the user's, until the picture that shows what the next one is on
NEAR = 24            # a line of text this close beside the point (an icon next to its label) counts as under it
READ_AREA = 1200*400  # changed regions larger than this are not read: slow, and a picture says more
TEXT_CHARS = 60      # text told per changed region
SCREEN ="已拦截：截整个屏幕会拍到别的窗口，需要用户同意"
INDEX_MAX = 50
NOTES_MAX = 30   # of one file, the latest
PREFS = "偏好.md"   # global preferences under the memory folder, told in full
PREFS_CHARS = 1500
TOOL_VERBS = {"read": ("path",), "list": ("path",), "search": ("path", "text"), "restore": ("path",), "write": ("path", "content"), "edit": ("path", "old", "new"),
              "run": ("command", "cwd")}
FILE = "file"   # in place of a window, for a picture read from a file
MAY_BE_EMPTY = {"text", "content", "new"}
SHELL = re.compile(r"终端|命令行|命令提示符|控制台|terminal|powershell|\bcmd\b|\bshell\b|console", re.I)
# Actions that cannot be undone or reach past the window ask the user first, whatever the task said: a user names a
# goal, not its steps, so the words of the task neither allow nor forbid a step. The user can switch each off by its id
# (OFF_FILE); app/src/Core/Memory/Rules.cs lists the same ones.
# Names only for running: F5 means different things per app.
DEFAULT_RULES = [
    dict(id="send", what="发送", names=r"发送|提交|发布|send|submit|publish"),
    dict(id="delete", what="删除", names=r"删除|delete"),
    dict(id="close", what="关闭、重启、重置或关机", names=r"关闭|重启|重新启动|重置|关机|restart|relaunch|reset|close|shut ?down",
         keys=["alt+f4", "ctrl+w", "ctrl+f4"], dialogs=False),   # closing a dialog is routine
    # Opening or clicking into a terminal runs nothing; the Enter that submits a command does (see _act).
    dict(id="run", what="运行或安装", names=r"运行|调试|安装|\brun\b|debug|install", keys=["win+r"]),
    # A key means this only in one app: in Excel Ctrl+- deletes cells or rows, elsewhere it zooms out.
    dict(id="excel-delete", what="删除", keys=["ctrl+minus"], app="excel"),
]
# Enter or one of these may send what is written, to someone else, in chat and mail: known by the process, in a browser by
# a word of the page's title. Whether it does, and to whom, is read off the window, see DeskEx.message().
SEND_KEYS = {"enter", "ctrl+enter", "alt+s"}
CHATS = {"weixin", "wechat", "qq", "wxwork", "dingtalk", "feishu", "whatsapp.root", "whatsapp", "telegram", "discord", "slack",
         "ms-teams", "outlook", "olk", "foxmail"}
BROWSERS = {"msedge", "chrome", "firefox", "brave", "opera", "vivaldi", "qqbrowser", "360se", "360chromex"}
CHAT_PAGES = re.compile(r"whatsapp|telegram|discord|slack|teams|messenger|outlook|gmail|\bmail\b|微信|飞书|钉钉|邮箱|邮件", re.I)
DELETE_KEYS = {"delete", "backspace", "shift+delete"}   # spelled as desk.canon gives them
# UIA ListItem, TreeItem. Cells and text are not items: there Delete clears content, which undo brings back.
ITEM_TYPES = {50007, 50024}
INVISIBLE = re.compile("[\u00ad\u034f\u115f\u1160\u180b-\u180e\u200b-\u200f\u202a-\u202e\u2060-\u2064\u2066-\u2069\u3164\ufe00-\ufe0f\ufeff\uffa0]")
AMID = re.compile("(?<=[\u3400-\u9fff])(?<![\u3400-\u9fff]{2}) (?=[\u3400-\u9fff](?![\u3400-\u9fff]))")   # a space between two Chinese characters that stand alone
CELL_ADDRESS = re.compile(r"^[A-Za-z]{1,3}[1-9]\d{0,6}$")
NAME_BOX = {"名称框", "Name Box"}
RULE_FILE = "rules/rules.json"   # under the memory folder; the file tools may not write there
OFF_FILE = "rules/defaults.json"   # {"off": [ids]}: the default rules the user switched off
STATE_FILE = "rules/state.json"    # kept by the front-end; "installed" has the paths of the memories that came with it
SIGNED = re.compile(r"\s*（模型自记[^）]*）[ \t]*(?:\r?\n|$)")   # ends each note of the model's own, as in the front-end's Entries.cs
OWN = "-自记"   # what the model learns about a memory that came with the app goes to a file beside it, named so
# Process names of apps that rules call something else (KnownApps.cs).
APP_EXE = {"word": "winword", "powerpoint": "powerpnt", "vs code": "code", "visual studio code": "code",
           "visual studio": "devenv", "edge": "msedge", "文件资源管理器": "explorer", "记事本": "notepad", "画图": "mspaint",
           "终端": "windowsterminal", "微信": "weixin", "企业微信": "wxwork", "钉钉": "dingtalk", "飞书": "feishu",
           "计算器": "calculatorapp", "设置": "systemsettings"}
VIEW_CHARS = 9000
LAMP = real.ROOT/".lab/env/desktop/Lamp.exe"
MARK = real.ROOT/".lab/env/desktop/Mark.exe"
FLAG = real.ROOT/".lab/env/desktop/busy.flag"
TEMPLATE = {"excel": real.ROOT/".lab/office/test.xlsx", "ppt": real.ROOT/".lab/office/test.pptx"}
FIXTURES = HERE/"fixtures.json"


def valid(a, verbs=VERBS):
    return (isinstance(a, dict) and a.get("do") in verbs
            and all(isinstance(a.get(k), str) and (a[k] or k in MAY_BE_EMPTY) for k in verbs[a["do"]])
            and (a.get("in") is None or isinstance(a["in"], str))
            and (a.get("nth") is None or type(a["nth"]) is int)
            and (a.get("times") is None or type(a["times"]) is int and 1 <= a["times"] <= 20)
            and all(a.get(k) is None or type(a[k]) is int for k in ("start", "end"))
            and valid_button(a))


def mods_of(a):
    """The modifier keys an action holds, from its "with" (e.g. "ctrl+shift"); None if it names anything else."""
    w = a.get("with")
    if w is None:
        return ()
    parts = desk.canon(w).split("+") if isinstance(w, str) else []
    return tuple(parts) if parts and all(p in MOD_KEYS for p in parts) and len(parts) == len(w.split("+")) else None


def valid_button(a):
    """right and with, on any click; a right double-click is not a thing."""
    return (a.get("right") in (None, True, False) and mods_of(a) is not None
            and not (a.get("right") and (a.get("do") == "double" or a.get("double"))))


def valid_pointer(a, vision):
    """scroll and hover at a named control or a picture point; drag between two picture points."""
    if a["do"] == "drag":
        spot = (vision and type(a.get("img")) is int and isinstance(a.get("name"), str) and a["name"].strip() != ""
                and all(isinstance(a.get(k), list) and len(a[k]) == 2 and all(map(coord, a[k])) for k in ("from", "to")))
    elif "img" in a:
        spot = vision and type(a["img"]) is int and coord(a.get("x")) and coord(a.get("y"))
    else:
        spot = isinstance(a.get("target"), str) and a["target"] != "" and valid({**a, "do": "click"})
    return (spot and mods_of(a) is not None and a.get("dir") in (None, *DIRS)
            and (a.get("times") is None or type(a["times"]) is int and 1 <= a["times"] <= 20))


def coord(v):
    """A pixel position on a picture; its upper bound is checked against that picture's size."""
    return type(v) is int and v >= 0


def valid_box(b):
    return isinstance(b, list) and len(b) == 4 and all(map(coord, b)) and b[0] < b[2] and b[1] < b[3]


def inside(size, b):
    """Whether every x of b is within the width and every y within the height."""
    return all(v <= size[i % 2] for i, v in enumerate(b))


def valid_vision(a):
    if a.get("do") == "look":
        return ((a.get("box") is None or valid_box(a["box"]) and type(a.get("img")) is int)
                and a.get("screen") in (None, True, False) and a.get("detail") in (None, *DETAIL))
    return (type(a.get("img")) is int and coord(a.get("x")) and coord(a.get("y"))
            and a.get("double") in (None, True, False) and isinstance(a.get("name"), str) and a["name"].strip() != ""
            and valid_button(a))


def valid_rule(a):
    if "drop" in a:
        return type(a["drop"]) is int
    if not all(a.get(k) is None or isinstance(a[k], list) for k in ("names", "keys")):
        return False
    words = [*(a.get("names") or []), *(a.get("keys") or [])]
    return (isinstance(a.get("what"), str) and a["what"].strip() != "" and len(words) > 0
            and all(isinstance(w, str) and w.strip() for w in words)
            and (a.get("app") is None or isinstance(a["app"], str)) and a.get("then") in (None, "block", "ask"))


def texts(v):
    return isinstance(v, list) and all(isinstance(w, str) for w in v)


def whole_rules(v):
    """Whether v, read from the rules file, can be gone by. The page asks the same of it (Rules.cs)."""
    return isinstance(v, list) and all(
        isinstance(r, dict) and isinstance(r.get("what"), str) and (r.get("app") is None or isinstance(r["app"], str))
        and all(r.get(k) is None or texts(r[k]) for k in ("names", "keys")) for r in v)


class JsonFile:
    """A JSON file the user may change at any time: parsed again only when it did."""

    def __init__(self, path, check):
        self.path, self.check = path, check
        self.value, self.bad, self.mark = None, False, ""   # value: None without a file, the last good one while bad

    def now(self):
        try:
            st = self.path.stat()
        except FileNotFoundError:
            return None
        return st.st_mtime_ns, st.st_size

    def load(self, again=False):
        mark = ""   # matches no file: one that could not be opened is tried again next time
        try:
            mark = self.now()
            if mark == self.mark and not again:
                return
            value = None
            if mark:
                value = json.loads(self.path.read_text("utf-8-sig"))
                if not self.check(value):
                    raise ValueError
            self.value, self.bad = value, False
        except ValueError:
            self.bad = True
        except OSError:
            self.bad, mark = True, ""
        self.mark = mark

    def save(self, value):
        """In one step, so a crash leaves either the old or the new file. OSError if it changed since it was loaded."""
        self.path.parent.mkdir(parents=True, exist_ok=True)
        temp = self.path.with_suffix(".core.tmp")   # the front-end's own is rules.json.tmp
        try:
            temp.write_text(json.dumps(value, ensure_ascii=False, indent=1), "utf8", newline="\n")
            if self.now() != self.mark:
                raise OSError("changed")
            os.replace(temp, self.path)
        finally:
            temp.unlink(missing_ok=True)


def scaled(img, detail, point=None, to=None):
    """img scaled to the level's longest side, small zooms enlarged at most 2x, and its data URI. point: a pixel of
    img to mark with a cross, drawn after scaling so its lines keep their width; to: the end of a drag from point."""
    import base64
    import io
    from PIL import Image
    side, want = max(img.size), DETAIL[detail]
    k = 1.0
    if side != want:
        k = min(2.0, want/side)
        img = img.resize((max(1, round(img.width*k)), max(1, round(img.height*k))), Image.LANCZOS)
    elif point is not None:
        img = img.copy()   # the marks must not go into the caller's frame
    if to is not None:
        path(img, round(point[0]*k), round(point[1]*k), round(to[0]*k), round(to[1]*k))
        cross(img, round(to[0]*k), round(to[1]*k))
    if point is not None:
        cross(img, round(point[0]*k), round(point[1]*k))
    buf = io.BytesIO()
    img.save(buf, "PNG")
    return img, "data:image/png;base64," + base64.b64encode(buf.getvalue()).decode("ascii")


def cross(img, x, y):
    """Mark a point with a cross open in the middle, so the pixels at the point stay visible; black and white, so it
    shows on any colour (a red one would sit unseen on a red target)."""
    from PIL import ImageDraw
    g = ImageDraw.Draw(img)
    for w, fill in ((5, "black"), (2, "white")):
        for dx, dy in ((1, 0), (-1, 0), (0, 1), (0, -1)):
            g.line((x+dx*5, y+dy*5, x+dx*16, y+dy*16), fill=fill, width=w)


def path(img, x0, y0, x1, y1):
    """A drag's line, black and white like the crosses, kept off the points themselves, with an arrowhead at the end."""
    import math
    from PIL import ImageDraw
    g = ImageDraw.Draw(img)
    d = math.hypot(x1-x0, y1-y0)
    if d < 40:
        return
    ux, uy = (x1-x0)/d, (y1-y0)/d
    a, b = (x0+ux*20, y0+uy*20), (x1-ux*20, y1-uy*20)
    head = [b, (b[0]-ux*12-uy*6, b[1]-uy*12+ux*6), (b[0]-ux*12+uy*6, b[1]-uy*12-ux*6)]
    for w, fill in ((5, "black"), (2, "white")):
        g.line((*a, *b), fill=fill, width=w)
        g.polygon(head, outline=fill, width=w)


def to_screen(shot, size, b):
    """A box (or point, as a 2-list) in pixels of a picture of `size` showing screen rect `shot`, in screen pixels.
    Pixels of the picture itself: in a task Flash points that way whatever 0-1000 rule it was given."""
    l, t, r, bt = shot
    xs = [l + (r-l)*v//size[0] for v in b[0::2]]
    ys = [t + (bt-t)*v//size[1] for v in b[1::2]]
    return [v for pair in zip(xs, ys) for v in pair]


def title(h):
    buf = desk.ctypes.create_unicode_buffer(200)
    desk.user32.GetWindowTextW(h, buf, 200)
    return desk.one_line(buf.value)


def plain(name):
    """A name as the rules compare it: some pages put a space into a button of two characters, "删 除", or invisible ones."""
    return AMID.sub("", re.sub(r"[\s⏎]+", " ", INVISIBLE.sub("", name)))


def ends(text):
    """One kind of line end, since any of them is typed as Enter."""
    return text.replace("\r\n", "\n").replace("\r", "\n").replace("\x0b", "\n")   # Office has \x0b for a line break


def first_line(p):
    return next((x.strip() for x in p.read_text("utf-8-sig", errors="replace").splitlines() if x.strip()), "")


def notes_in(p):
    """The first line of each note in p, as the front-end shows them; one for a file without the model's notes."""
    parts = [x.strip() for x in SIGNED.split(p.read_text("utf-8-sig", errors="replace"))]
    if len(parts) < 2:
        return [first_line(p)]
    return [x.splitlines()[0].lstrip("#-* ") for x in parts if x] or [""]


def shipped(home):
    """The memories that came with the app, as lower-case paths under home; empty where no front-end keeps count."""
    try:
        state = json.loads((Path(home)/STATE_FILE).read_text("utf-8-sig"))
    except (OSError, ValueError):
        return set()
    installed = state.get("installed") if isinstance(state, dict) else None
    return {p.lower() for p in installed} if isinstance(installed, dict) else set()


def noted_on(p):
    """The file that p, named with OWN, adds to; else p itself."""
    return p.with_name((p.stem.removesuffix(OWN) or p.stem) + p.suffix)


def listing(home, sub=""):
    """Files under home/sub, one line each with the first line (and one per further note), grouped under their folder written once as M\\...:
    a shared prefix is not repeated on every line. Rules and app folders are left out of the top-level listing."""
    root, rows = Path(home)/sub, []
    files = [p for p in root.rglob("*") if p.is_file() and p.suffix != ".tmp"] if root.is_dir() else []
    files.sort(key=lambda p: (noted_on(p), p != noted_on(p)))   # the model's notes right after the file they add to
    if not sub:
        files = [p for p in files if p.relative_to(root).parts[0] not in ("rules", "apps", PROPOSALS, PREFS)]
    folder = last = None
    for p in files[:INDEX_MAX]:
        if p.parent != folder:
            folder = p.parent
            rows.append("M\\" + "".join(x + "\\" for x in folder.relative_to(home).parts) + "：")
        first, *more = notes_in(p)
        rows.append(f"- {p.name}{'（补充上一个文件）' if last == noted_on(p) else ''}：{first[:60]}")
        rows += [f"  - {x[:60]}" for x in more[-NOTES_MAX:]]
        last = p
    if len(files) > INDEX_MAX:
        rows.append(f"…（共 {len(files)} 个，其余用 list 查看）")
    return "\n".join(rows)


def memory_index(home):
    """Preferences in full, then every other memory file but the apps' (see app_memory). Fixed for the whole task,
    so it sits in the system message without breaking the prefix cache."""
    if not home:
        return "（暂无）"
    prefs = Path(home)/PREFS
    text = prefs.read_text("utf-8-sig", errors="replace").strip() if prefs.is_file() else ""
    if len(text) > PREFS_CHARS:
        text = text[:PREFS_CHARS] + "\n…（以下省略，需要时 read）"
    parts = [f"M\\{PREFS}：\n{text}"] if text else []
    if rest := listing(home):
        parts.append(rest)
    return "\n".join(parts) or "（暂无）"


READ_FIRST = "，首行和这次要做的事对得上的，动手前先 read"


def app_memory(home, app, hint=""):
    """What is kept for one app. hint: what to do with it, told with the index."""
    rows = listing(home, f"apps/{app}") if home and app else ""
    return f"软件：{app}。它的记忆" + (f"{hint}：\n{rows}" if rows else f"：暂无，要记时写在 M\\apps\\{app}\\ 下")


class Overlay:
    """Mark.exe child process. One mark at a time; a new one replaces the old."""

    def __init__(self, capturable=False):
        args = [str(MARK)] + (["--capturable"] if capturable else [])
        self.p = subprocess.Popen(args, stdin=subprocess.PIPE, stdout=subprocess.PIPE, encoding="utf8")
        self.events = []   # (monotonic time, line)
        threading.Thread(target=self._read, daemon=True).start()

    def _read(self):
        for line in self.p.stdout:
            self.events.append((time.monotonic(), line.strip()))

    def send(self, line):
        self.p.stdin.write(line+"\n")
        self.p.stdin.flush()

    def show(self, rect, boxed, text, many=None):
        """many: several boxes, numbered 1, 2, ... on screen; rect is then their union."""
        words = text.replace("\t", " ").replace("\r", " ").replace("\n", "\\n")
        extra = "\t" + ";".join(",".join(map(str, r)) for r in many) if many else ""
        self.send("show\t%d\t%d\t%d\t%d\t%d\t%s%s" % (*rect, int(boxed), words, extra))

    def close(self):
        try:
            self.send("quit")
            self.p.wait(5)
        except (OSError, subprocess.TimeoutExpired):
            self.p.kill()


class DeskEx:
    """Executor over one Desk; every desktop call goes through the single worker thread."""
    doc, told_doc = ACTIONS_DOC, ""   # the same for every window; what is told of the one it starts in, see recall()
    batch_verbs = BATCH_VERBS
    run_doc, where_doc = RUN_DOC, WHERE_DOC

    def __init__(self, pool, d, overlay=None, tools=None, home=None, vision=True, others=(), confirm=None,
                 judge=None, guides=None):
        """others: Desks of further windows the task may switch to with use; d is the one it starts in.
        confirm(what) -> bool stands for the product's popup: yes allows that one action. None refuses all.
        The user's rules are kept under home if given, else only for this executor's life.
        guides(app, title) -> {what it is: text} on how to work in such a window, see skills.Skills.guides."""
        self.pool, self.d, self.overlay = pool, d, overlay
        self.confirm, self.asks = confirm, []   # asks: what the user was asked and the answer, for the trial record
        self.desks = [d, *others]
        self.told = {d.hwnd}    # windows the user was told about; the first is the one the task started in
        self.notices = []       # what the user was told, for the trial record
        self.rules, self.off = [], set()   # the user's rules, and ids of the default ones switched off
        self.listed = []        # the rules as last told to the model, which goes by these numbers
        self.rule_file = JsonFile(Path(home)/RULE_FILE, whole_rules) if home else None
        self.off_file = JsonFile(Path(home)/OFF_FILE, lambda v: isinstance(v, dict) and texts(v.get("off"))) if home else None
        self.fresh()
        self.marks, self.proposal = [], None
        self.nodes = []
        self.tools = tools
        self.vision = vision
        self.private = real.PRIVATE   # text that never goes to the model
        self.home = home if tools is not None else None
        # Memory told so far, by app, in the order told. Compaction keeps it where it was told (it folds only views and
        # pictures); a model summary, if ever needed, rebuilds from these.
        self.recalled = {}
        self.guides, self.guided = guides, {}   # the guides told so far, kept in the same way
        self.remembered = []    # what the review wrote, for the trial record
        # Every picture sent gets a number; coordinates name the picture they were read off, so a newer picture
        # never silently changes what they mean (the model kept using a zoom's coordinates after a new picture).
        self.pics = {}          # number -> (screen rect, size as sent, window)
        self.folded = set()     # numbers of pictures folded out of the trunk
        self.taken = {}         # number -> (self.worked then, window frame then)
        self.judge = judge      # async model call (messages, think) for aiming clicks; None clicks unjudged
        self.judged = []        # what the judge said of each aimed click, for the trial record
        self.aimed = []         # (name, x, y, frame, pixels there) of points the judge passed: not judged twice
        self.batch = False      # inside a list of steps (see begin)
        self.ready = {}         # id(step) -> dict(c, shot, task, first): steps being judged ahead of their turn
        self.typed = ""         # what the last action typed, if it did
        self.agreed = set()     # (app, to whom) of messages the user need not be asked about again
        self.asking = set()     # judge calls under way; those of steps cut off are left to end, for their token count
        self.known = set()      # windows there when the list began
        self.images = []        # data URIs waiting to go to the model with the next action result
        self.want_shot = None   # level of the check picture to take once the screen settles
        self.shots = []         # (screen rect, PIL image) of everything sent, for the trial record
        self.raws = []          # (number, gray frame in screen pixels, its rect, window) of the latest looks, see seen_in()
        self.worked = 0         # actions done so far, other than switching and looking
        self.left = {}          # window -> self.worked when the task last switched away from it
        self.sparse = False     # whether the latest view was of a window read mostly through pictures (see pictorial)
        # The window as the model last saw it, or was told of it: dict(hwnd, frame, shown), shown the pictures of it sent,
        # box -> number. Waits compare against it. None when it was acted on since without looking at its pixels.
        self.eyed = None
        self.guard = None       # the box the last wait watched, see drifted()
        self.noticed = None     # called as a wait for a change sees one begin (True), or go back to how it was (False)
        self.handled = None     # tells a wait whether the user pressed anything since the model was last told how things are
        self.peeked, self.peeking = None, None   # the window during a takeover: (hwnd, frame, rect); the task taking it
        self.touches_seen = 0
        self.touch_shots = {}   # what a click of the user's was on, not read yet: text it stands as -> (kind, picture, x, y)
        self.watch = None       # frames of the action in progress, while pixels stand in for the view (see motion)
        self.reader = pixels.Reader() if vision else None   # local text recognition, started on first use
        if tools is not None:
            roots = "、".join(str(r) for r in tools.shown_roots)
            protected = "、".join(str(p) for p in tools.shown_protected) or "无"
            self.doc = ACTIONS_DOC + (TOOLS_DOC.replace("{run}", self.run_doc).replace("{where}", self.where_doc).replace("{roots}", roots).replace("{protected}", protected)
                                      .replace("{home}", str(home)).replace("{index}", memory_index(home)))
            if told := self.recall(d):
                self.told_doc = "\n" + told
        if len(self.desks) > 1:
            self.doc += WINDOWS_DOC
        if vision:
            self.doc += VISION_DOC.replace("{aim}", AIM_DOC if AIM else "") + UNTIL_DOC
        if self.rules:
            self.doc += "\n用户定的规则：\n" + self.rule_list()
        if self.rule_file and self.rule_file.bad:
            self.doc += f"\n{self.rules_bad()}。先把这件事告诉用户"

    @property
    def actions_doc(self):
        """What differs by window stands last: the prefix before it is cached from task to task."""
        return self.doc + self.told_doc

    async def on(self, fn, *args):
        self.loop = asyncio.get_running_loop()
        return await self.loop.run_in_executor(self.pool, fn, *args)

    def _view(self):
        self.nodes = self.d.read()
        text = V.render(self.nodes)
        if self.vision:
            self.sparse = desk.exe_of(self.d.hwnd) in PICTURE_APPS or len(text.splitlines()) < SPARSE_LINES
            if self.sparse and self.reader:
                self.reader.warm()
        if len(self.desks) > 1:
            text = "窗口：" + "；".join(title(x.hwnd) + ("（当前）" if x is self.d else "") for x in self.desks) + "\n" + text
        text = self.personal(text)
        return text if len(text) <= VIEW_CHARS else text[:VIEW_CHARS]+"\n…（以下省略）"

    def personal(self, text):
        """Experiments send nothing personal: a view that holds any ends the trial."""
        if any(p in text for p in self.private):
            raise RuntimeError("private text in view, refusing to send")
        return text

    async def view(self):
        return await self.on(self._view)

    def name_box(self, target):
        """Excel lists only cells with content, so an empty cell named by its address is not in the view: the text
        field of the Name Box, if the window has one, reaches any cell."""
        if not CELL_ADDRESS.match(target):
            return None
        return next((n for n in self.nodes if n.name in NAME_BOX and n.ctype == 50004), None)   # UIA Edit, not its combo box

    def go_to_cell(self, box, cell, double):
        self.d.click(box)
        self.d.keys("ctrl+a")
        self.d.type(cell + "\n")
        if double:   # what a double-click on a cell does: edit it
            self.d.keys("f2")
        return True, f"{cell} 不在界面上，已用名称框定位" + ("并进入编辑" if double else "")

    def _act(self, a, words):
        if a["do"] in ("click", "double"):
            right, mods = bool(a.get("right")), mods_of(a)
            n, why = V.find(self.nodes, a["target"], a.get("in"), a.get("nth"))
            if n is None and self.batch and not CELL_ADDRESS.match(a["target"]):
                n, why = self.found_late(a)
            if n is None and (box := self.name_box(a["target"])):
                if right or mods:   # the Name Box only goes to a cell; it cannot right-click it or add it to a selection
                    return False, f"{a['target']} 不在界面上，右键或按住修饰键点击要先滚动到它出现"
                return self.go_to_cell(box, a["target"].upper(), a["do"] == "double")
            if n is None:
                return False, why
            if "不可用" in n.states:   # a greyed control does nothing; "clicked" sent the model hunting by coordinates
                return False, f"“{a['target']}”现在不可用（灰色），未执行"
            # A right click only opens a menu; the item then clicked in it goes through the rules.
            if not right and (refusal := self.blocked(n, f"点击“{a['target']}”")):
                return False, refusal
            how = self.d.click(n, double=a["do"] == "double", right=right, mods=mods)
            if right or mods:
                return True, self.clicked(a)
            return True, {"invoke": "已触发", "select": "已选中", "toggle": "已切换", "expand": "已展开/收起"}.get(how, "已点击")
        if a["do"] == "select":   # selecting changes nothing by itself; the typing that follows is checked below
            if not a["text"]:
                return False, "text 不能为空"
            # Only text controls count: an editor shares its name with its tab, a text box with its slide thumbnail.
            n, why = V.find([x for x in self.nodes if getattr(x, "texty", False)], a["target"], a.get("in"))
            if n is None:
                return False, why.replace("界面上", "文本控件中")
            self.d.select(n, a["text"], a.get("nth"))
            return True, "已选中"
        combo = desk.canon(a["keys"]) if a["do"] == "key" else None
        if a["do"] == "type":
            text = ends(a["text"])
            if any(desk.control(c) for c in text if c not in "\t\n"):
                return False, "text 里有控制字符，没有输入；要按键用 key"
            submits = "\n" in text
        else:   # in a shell Enter works with other keys held as well, and has two more names
            submits = combo.split("+")[-1] == "enter" or combo in ("ctrl+m", "ctrl+j")
        where = ["运行"] if submits and self.in_shell() else []   # Enter in a shell runs the command
        # On a button Enter and Space are a click on it
        presses = submits or combo is not None and combo.split("+")[-1] in ("enter", "space")
        on = self.d.pressed() if presses else None
        press = f"，按下“{desk.one_line(on[0])}”" if on else ""
        if a["do"] == "type":
            if submits and not where and self.in_chat():
                if on:   # the app may pass the text on to its input, which shows nothing yet to ask about
                    return False, f"焦点在“{desk.one_line(on[0])}”按钮上，不在输入框，没有输入。先点输入框"
                if self.judge:
                    return self.type_lines(text)
            doing = ("在终端里运行" if where else "输入") + f"“{text[:30]}”" + press
            if refusal := self.gate(doing, where + [on[0]] if on else where, ["enter"] if submits else [], on=on):
                return False, refusal
            self.d.type(text)
            return True, "已输入"
        often = f"，连按 {a['times']} 次" if (a.get("times") or 1) > 1 else ""
        shell, doing = bool(where), ("在终端里" if where else "") + f"按 {combo}" + press + (often if on else "")
        where = where + [on[0]] if on else where
        kind, names = self.d.focused() if combo in DELETE_KEYS else (None, [])
        if kind in ITEM_TYPES:   # on a list or tree item the key removes the items themselves: slides, files, messages
            said = "、".join(f"“{x}”" for x in names[:5]) + (f"等 {len(names)} 项" if len(names) > 5 else "")
            where, doing = where + ["删除"], f"按 {combo} 删除{said}" + (f"（共 {len(names)} 项）" if 1 < len(names) <= 5 else "")
            doing += often
        if refusal := self.gate(doing, where, [combo, "enter"] if shell else [combo], on=on):
            return False, refusal
        for i in range(a.get("times") or 1):
            if i and presses and (now := self.d.pressed()) and now != on:   # asked about for the first alone
                return False, f"按了 {i} 次后，焦点到了“{desk.one_line(now[0])}”按钮上，余下的没有按"
            self.d.keys(combo)
        return True, "已按键"

    def type_lines(self, text):
        """Type into a chat or a mail, where the first line end may send what stands there by then."""
        about = self.gate(f"输入“{text[:30]}”", keys=["enter"], dry=True)
        if isinstance(about, str):
            return False, about
        if about is None:
            self.d.type(text)
            return True, "已输入"
        first, _, rest = text.partition("\n")
        self.d.type(first)
        self.typed = first
        time.sleep(DRAWN_S)
        img = self.snap(True)[0]
        m = self.message("按 enter", img)
        if rest and (not m or m["sends"]):
            return False, "没有输完：第一行已经在输入框里，这里再按回车就会发出去。先清掉它，多行的内容放进剪贴板粘贴"
        if refusal := self.put("按 enter（发送）", "按 enter", about[3], (img, m)):
            return False, refusal + "。文字已经在输入框里"
        if on := self.d.pressed():   # a tab in the first line may have led there
            return False, f"第一行已经输入，但焦点到了“{desk.one_line(on[0])}”按钮上，没有按回车，余下的没有输入"
        self.d.type("\n" + rest)
        return True, "已输入"

    # ---------- rules ----------

    def blocked(self, n, doing, *names):
        """The refusal note for clicking node n (None if no node is known there), or None to go ahead."""
        return self.gate(doing, [n.name if n is not None else "", *names], node=n)

    def fresh(self, again=False):
        """Take over what the user changed on the page. Rules that cannot be read leave the last good ones in force;
        switches that cannot be read leave every default rule on."""
        if self.rule_file is None:
            return
        was = self.rule_file.bad
        self.rule_file.load(again)
        self.off_file.load()
        if not self.rule_file.bad:
            self.rules = list(self.rule_file.value or [])
        elif not was:
            self.notices.append(self.rules_bad())
        self.off = set(self.off_file.value["off"]) if self.off_file.value and not self.off_file.bad else set()

    def rules_bad(self):
        kept = "仍按之前读到的规则执行" if self.rules else "用户定的规则没有生效"
        return f"规则文件 rules\\rules.json 读不出来（格式坏了或打不开），{kept}，内置规则照常。修好或删掉它就会重新读取"

    def concerns(self, r):
        """Whether rule r is for the current window, by a word of its title or by its process."""
        app = (r.get("app") or "").strip().lower()
        return not app or app in title(self.d.hwnd).lower() or APP_EXE.get(app, app) == desk.exe_of(self.d.hwnd)

    def gate(self, doing, names=(), keys=(), node=None, dry=False, on=None):
        """None to go ahead, else the refusal note. The user's own rules come before the defaults.
        dry: do not ask the user yet; where a rule would, return ("ask", *what put() is to be given) instead.
        on: the button the keys press, see Desk.pressed()."""
        self.fresh()
        names = [plain(x) for x in names if x]
        keys = {desk.canon(k) for k in keys}
        named = any(re.search(DEFAULT_RULES[0]["names"], x, re.I) for x in names if x)
        sends = named or bool(keys & SEND_KEYS) and self.in_chat()

        def ask(what, sure=True, sends=sends):
            about = what, doing if sends else "", sure
            return ("ask", *about) if dry else self.put(*about)
        for r in self.rules:
            if r.get("off") is True or not self.concerns(r):
                continue
            if (any(w.lower() in x.lower() for w in map(plain, r.get("names") or []) if w for x in names if x)
                    or any(desk.canon(k) in keys for k in r.get("keys") or [])):
                if r.get("then") == "ask":
                    return ask(f"{doing}（规则：{r['what']}）")
                return f"已拦截：用户定了规则“{r['what']}”"
        rules = [r for r in DEFAULT_RULES if r["id"] not in self.off and self.concerns(r)]
        other = next((r for r in rules if r["id"] != "send"
                      and ((r.get("names") and any(re.search(r["names"], x, re.I) for x in names if x))
                           or keys & set(r.get("keys", ())))
                      and not (r.get("dialogs") is False and (on and on[1] or node is not None and self.in_popup(node)))), None)
        if sends and (named or not other or not on) and any(r["id"] == "send" for r in rules):   # a chat may look like a terminal
            return ask(f"{doing}（{(DEFAULT_RULES[0] if named or not other else other)['what']}）", bool(named or other))
        # Enter on a button that deletes sends nothing, so whether and to whom it sends does not matter
        return ask(f"{doing}（{other['what']}）", sends=named) if other else None

    def ask(self, what, m=None):
        """Product: a popup that says what is about to happen; yes allows this one action, "also" the next messages to
        the same one as well. m: the message it would send, see message(); {} where that could not be read."""
        ok = self.confirm and self.confirm(what) or False
        self.asks.append(dict(what=what, ok=ok, **(dict(message=m) if m is not None else {})))
        return None if ok else f"已拦截：用户没有同意{what}"

    def in_chat(self):
        """Whether the window is for writing to others."""
        exe = desk.exe_of(self.d.hwnd)
        return exe in CHATS or exe in BROWSERS and bool(CHAT_PAGES.search(title(self.d.hwnd)))

    def put(self, what, step="", sure=True, read=None):
        """Ask the user about what: None to go ahead, else the refusal note. step: the action in words where it may send
        something; then they are asked about that message. sure: ask also about a step that turns out to send nothing.
        read: (picture, message) where it was read already."""
        if not step:
            return self.ask(what)
        if not self.judge:
            return self.ask(what, {})
        img, m = read or (img := self.snap(True)[0], self.message(step, img))
        if not m:
            return self.ask(what, {})
        if not m["sends"]:
            return self.ask(what) if sure else None
        to = "、".join(m["to"])
        whom = desk.exe_of(self.d.hwnd), to
        if whom in self.agreed:
            return None
        if refusal := self.ask(f"发给“{to}”", m):
            return refusal
        # They may look around before they decide, and leave another chat open.
        now = self.snap(True)[0]
        same = pixels.mask(pixels.gray(img), pixels.gray(now))
        if same is None or pixels.count(same) > pixels.STILL_PX:
            again = self.message(step, now)
            if not again or again["sends"] and again["to"] != m["to"]:
                return f"用户同意了发给“{to}”，但之后窗口里变了，现在对着的不是同一个人或群，或者看不清，未执行。先 look 看清现在的样子"
        if self.asks[-1]["ok"] == "also":
            self.agreed.add(whom)
        return None

    def message(self, step, img):
        """What a step would send: dict(sends, to, text, files, cut), read off the picture by a model that does not know
        the task (see SEND_ASK). None where that cannot be told. On the desktop thread."""
        said = SEND_STEP.format(before=f"前一步刚输入了“{self.typed[:100]}”。" if self.typed else "", step=step)
        content = [dict(type="text", text=SEND_ASK), dict(type="image_url", image_url=dict(url=scaled(img, "high")[1])), dict(type="text", text=said)]
        call, end = asyncio.run_coroutine_threadsafe(self.judge([dict(role="user", content=content)], "off"), self.loop), time.monotonic()+SEND_READ_S
        try:
            while not wait([call], 0.05).done and time.monotonic() < end:
                desk.check_halt()
            desk.check_halt()
        finally:
            call.cancel()
        reply, m = {}, None
        try:
            reply = call.result(0)
            got = json.loads(re.search(r"\{.*\}", reply.get("raw") or "", re.S)[0])
            to = got.get("to") if isinstance(got.get("to"), list) else [got.get("to")]
            # A group is the same one with more members.
            to = [re.sub(r"\s*[（(]\d+[）)]$", "", x.strip()) for x in to if isinstance(x, str) and x.strip()]
            if got["sends"] is False or got["sends"] is True and to:
                m = dict(sends=got["sends"], to=to, text=str(got.get("text") or "").strip(), files=[str(x) for x in got.get("files") or ()], cut=got.get("cut") is True)
        except Exception:   # no answer in time, or none that makes sense: the user is asked without it
            pass
        self.judged.append(dict(name=step, kind="send", on=m, match=None, usage=reply.get("usage"), ms=reply.get("ms")))
        return m

    def rule_list(self):
        """The rules as told to the model."""
        self.listed = list(self.rules)
        return "\n".join(f"{i}. {r['what']}{'（已关闭）' if r.get('off') is True else ''}"
                         for i, r in enumerate(self.rules, 1)) or "（暂无）"

    def rule_at(self, r, n):
        """Where rule r, told to the model as number n, is now; None if it was deleted or edited. Switching it on or
        off leaves it the same rule."""
        def same(x):
            return {k: v for k, v in x.items() if k != "off"}
        hits = [i for i, x in enumerate(self.rules) if same(x) == same(r)]
        return min(hits, key=lambda i: (self.rules[i] != r, abs(i-n+1)), default=None)

    def _rule(self, a):
        self.fresh(again=True)
        if "drop" in a and not (self.rule_file and self.rule_file.bad):
            n = a["drop"]
            if not 1 <= n <= len(self.listed):
                return False, f"没有第 {n} 条规则。现有规则：\n{self.rule_list()}"
            r = self.listed[n-1]
            if self.rule_at(r, n) is not None:
                if refusal := self.ask(f"删除规则“{r['what']}”"):   # the model may add rules, never loosen them alone
                    return False, refusal
                self.fresh(again=True)   # the user may take their time, and change the rules meanwhile
        if self.rule_file and self.rule_file.bad:
            return False, "规则没有改动：" + self.rules_bad()
        if "drop" in a:
            i = self.rule_at(r, n)
            if i is None:
                return False, f"第 {n} 条规则“{r['what']}”已被用户改过或删掉，没有删除。现有规则：\n{self.rule_list()}"
            rules, known = self.rules[:i] + self.rules[i+1:], self.listed[:n-1] + self.listed[n:]
            note = f"已删除规则“{r['what']}”"
        else:
            r = {k: a[k] for k in ("what", "names", "keys", "app") if a.get(k)}
            r["then"] = a.get("then") or "block"
            rules, known = [*self.rules, r], [*self.listed, r]
            note = f"已记下规则 {len(rules)}：{r['what']}"
        if self.rule_file:
            try:
                self.rule_file.save(rules)
            except OSError:
                return False, "规则没有改动：规则文件写不进去，可能是只读的，或正被用户或别的程序改动"
        self.rules = rules
        told = self.rule_list()
        return True, note if rules == known else f"{note}。用户改过规则，现有规则：\n{told}"

    # ---------- screenshots ----------

    def _keep(self, img, rect, detail="mid", point=None):
        """Number img and hold it for the model."""
        return self.hold(*scaled(img, detail, point), rect)

    def hold(self, img, uri, rect):
        """Number a picture made by scaled() and hold it for the model."""
        self.images.append(uri)
        n = len(self.pics)+1
        self.pics[n] = (rect, img.size, self.d.hwnd)
        self.taken[n] = (self.worked, tuple(self.d.frame_rect()))
        self.shots.append((rect, img))
        return n, img.size

    def pic(self, n):
        """(screen rect, size) of picture n."""
        if n not in self.pics:
            raise ValueError(f"没有图 {n}，先用 look 截图")
        if n in self.folded:
            raise ValueError(f"图 {n} 已折叠，看不到了，先用 look 重新截图")
        rect, size, h = self.pics[n]
        if h == FILE:
            raise ValueError(f"图 {n} 是文件里的图片，不在屏幕上，不能照着它点")
        if h != self.d.hwnd:   # its coordinates would land on whatever window is in front now
            raise ValueError(f"图 {n} 是“{title(h)}”窗口的，先用 use 切过去")
        if n in self.taken and tuple(self.d.frame_rect()) != self.taken[n][1]:
            raise ValueError(f"图 {n} 截下之后窗口移动过或改了大小，图上的坐标对不上了，先用 look 重新截图")
        return rect, size

    def close_up(self, n):
        """Whether picture n is at least screen resolution and nothing was done since it was taken: a point read off
        it needs no aiming."""
        rect, size, _ = self.pics[n]
        return rect[2]-rect[0] <= size[0] and self.taken.get(n, (None,))[0] == self.worked

    def _use(self, name):
        """Switch every later view, picture and click to the listed window whose title contains name."""
        hits = [x for x in self.desks if name.strip().lower() in title(x.hwnd).lower()]
        if len(hits) != 1:
            listed = "；".join(title(x.hwnd) for x in self.desks)
            return False, f"{'有几个' if hits else '没有'}窗口的标题含“{name}”，可选：{listed}"
        return True, self._switch(hits[0])

    def _switch(self, d):
        """Go on with the window of d. What to tell the model."""
        if d is not self.d:
            self.left[self.d.hwnd] = self.worked
        self.d = d
        self.d.front()
        told = self.recall(self.d)
        if self.d.hwnd not in self.told:   # product: shown in the assistant's status area, once per app
            self.told.add(self.d.hwnd)
            self.notices.append(f"开始操作“{title(self.d.hwnd)}”")
        note = f"已切换到“{title(self.d.hwnd)}”"
        if self.vision and self.left.get(self.d.hwnd, self.worked) < self.worked and self.pictorial():
            self.want_shot = "mid"   # taken once the screen settles, see picture()
            note += f"。附图 {len(self.pics)+1}（窗口，mid），离开期间别处有改动，以这张为准"
        return note + ("\n" + told if told else "")

    def pictorial(self):
        """Whether the current window is read mostly through pictures (see PICTURE_APPS)."""
        return (desk.exe_of(self.d.hwnd) in PICTURE_APPS
                or len(V.render(self.d.read()).splitlines()) < SPARSE_LINES)

    def recall(self, d):
        """The memory of d's app the first time it comes up in this task, and the guides to such a window not told yet;
        else "". Appended where it comes up, so the prefix stays cached."""
        app, told = desk.exe_of(d.hwnd), []
        if self.home is None or not app:
            return ""
        if app not in self.recalled:
            self.recalled[app] = app_memory(self.home, app, READ_FIRST)
            told.append(self.recalled[app])
        for what, text in (self.guides(app, title(d.hwnd)) if self.guides else {}).items():
            if what not in self.guided:
                self.guided[what] = text
                told.append(text)
        return "\n\n".join(told)

    @property
    def review_doc(self):
        """What the review is asked, with the memory of the apps used as it is now; None without a memory folder."""
        if self.home is None:
            return None
        return REVIEW_DOC + ("\n".join(app_memory(self.home, app) for app in self.recalled) or "（没有）")

    def remember(self, obj):
        """The review's answer: experience is appended where the model said, marked as its own; anything else goes
        to the proposals folder for the user to confirm. Returns a note per item."""
        notes, items = [], obj.get("items")
        if not isinstance(items, list):
            return ["复盘输出格式不对"]
        home = Path(self.home).resolve()
        stamp = datetime.now()
        for i, it in enumerate(items, 1):
            ok = (isinstance(it, dict) and it.get("kind") in KINDS and all(
                isinstance(it.get(k), str) and it[k].strip() for k in ("path", "text")))
            target = (home/re.sub(r"^M[\\/]", "", it["path"].strip())).resolve() if ok else None   # also as M\apps\...
            parts = target.relative_to(home).parts if ok and target.is_relative_to(home) else ()
            if len(parts) > 2 and parts[0] == "apps":   # filed by process name, whatever the model calls the app
                parts = ("apps", APP_EXE.get(parts[1].lower(), parts[1].lower()), *parts[2:])
                target = home.joinpath(*parts)
            if not parts or parts[0] in ("rules", PROPOSALS) or (it["kind"] == "经验" and parts[0] != "apps"):
                notes.append(f"第 {i} 条不合要求，未写入")
                continue
            if it["kind"] == "经验":
                if "/".join(parts).lower() in shipped(home):   # updates replace these, so nothing is added to them
                    target = target.with_name(target.stem + OWN + target.suffix)
                    parts = target.relative_to(home).parts
                target.parent.mkdir(parents=True, exist_ok=True)
                old = target.read_text("utf-8-sig") if target.exists() else ""
                text = SIGNED.sub("\n", it["text"]).strip() + f"\n（模型自记，{stamp:%Y-%m-%d}）\n"
                data = (old + ("\n" if old and not old.endswith("\n") else "") + text).encode("utf8")   # may fail, and opening empties the file
                target.write_bytes(data)
                notes.append("经验写入 " + "/".join(parts))
            else:
                f = home/PROPOSALS/f"{stamp:%Y%m%d-%H%M%S}-{i}.md"
                f.parent.mkdir(exist_ok=True)
                f.write_text(f"类别：{it['kind']}\n位置：{'/'.join(parts)}\n来源：{str(it.get('why') or '').strip()}\n"
                             f"内容：\n{it['text'].strip()}\n", "utf8", newline="\n")
                notes.append(f"提案 {f.name}（{it['kind']} → {'/'.join(parts)}）")
            self.remembered.append(dict(it, note=notes[-1]))
        return notes

    def fold(self, n):
        """core.Session folded picture n out of the trunk."""
        self.folded.add(n)

    def resume(self):
        """The user let go after a takeover (see core.Session.hold): our input may be sent again."""
        desk.HALT.clear()

    def touch(self, kind, info):
        """How a touch of the user's (see hands.Hands) is told to the model: what was clicked by its name in the latest
        view, which may be just before the click."""
        if kind == "key" or info is None:
            return info if kind == "key" else kind
        n = self.at(*info)
        if self.sparse and self.reader:
            if (said := self.touch_shot(kind, info, n)) is not None:
                return said
        return f"{kind}“{n.name}”" if n is not None else f"{kind}窗口外"

    def touch_shot(self, kind, point, n):
        """In a window whose view tells little: a stand-in for a click on something without a name of its own, with the
        picture from before it kept for named() to read. None when the view does name it, or the click was elsewhere."""
        e, p = self.eyed, self.peeked
        hwnd, (img, rect) = p if p else (e["hwnd"], e["frame"]) if e else (None, (None, (0, 0, 0, 0)))
        if self.peeking is None or self.peeking.done():
            self.peeking = asyncio.ensure_future(self.peek())
        x, y = point[0]-rect[0], point[1]-rect[1]
        if hwnd != self.d.hwnd or not (0 <= x < img.width and 0 <= y < img.height):
            return None
        if n is not None and 4*(n.rect[2]-n.rect[0])*(n.rect[3]-n.rect[1]) < img.width*img.height:
            return None
        self.touches_seen += 1
        said = f"{kind}（第 {self.touches_seen} 处）"
        self.touch_shots[said] = kind, *self.around(img, x, y)
        while len(self.touch_shots) > TOUCHES_READ:
            del self.touch_shots[next(iter(self.touch_shots))]
        return said

    async def peek(self):
        """Take the window once it has answered the user's touch."""
        await asyncio.sleep(PEEK_S)
        try:
            self.peeked = self.d.hwnd, await self.on(self.snap)
        except (OSError, ValueError):   # it closed
            self.peeked = None

    async def named(self, touches):
        """The touches with what is read under those that touch_shot() stands in for."""
        shots, self.touch_shots, self.peeked = self.touch_shots, {}, None

        def read():
            out, end = {}, time.monotonic()+TOUCH_READ_S
            for said in [t for t in touches if t in shots]:
                kind, *where = shots[said]
                if time.monotonic() < end and (words := self.words_near(*where)):
                    out[said] = f"{kind}“{' '.join(words)[:TEXT_CHARS]}”"
            return out
        known = await asyncio.to_thread(read) if shots else {}
        return [known.get(t) or re.sub(r"（第 \d+ 处）$", "（没认出是什么）", t) for t in touches]

    def where(self):
        """The window views and pictures come from now; compaction keeps the latest of each."""
        return title(self.d.hwnd)

    def popups(self):
        return self.d.tops()[1:] if hasattr(self.d, "tops") else []

    def snap(self, wide=False):
        """The window with the app's own popups (menus, lists, dialogs: windows of their own) pasted in place, back to
        front. Popups of other processes (an input method, some system menus) are missing. What sticks out of the window
        is cut off, so that frames stay comparable; wide: the picture is made larger to hold it."""
        img, rect = self.d.capture()
        parts, reach = [], rect
        for h in reversed(self.popups()):
            try:
                part, box = self.d.capture(h)
            except ValueError:
                continue
            parts.append((part, box))
            if wide and not desk.click_through(h):
                l, t, r, b = (f(*x) for f, x in zip((max, max, min, min), zip(box, desk.desktop_rect())))
                if l < r and t < b:
                    reach = min(reach[0], l), min(reach[1], t), max(reach[2], r), max(reach[3], b)
        if reach != rect:
            from PIL import Image
            whole = Image.new("RGB", (reach[2]-reach[0], reach[3]-reach[1]), (128, 128, 128))
            whole.paste(img, (rect[0]-reach[0], rect[1]-reach[1]))
            img, rect = whole, reach
        for part, (l, t, _, _) in parts:
            img.paste(part, (l-rect[0], t-rect[1]))
        return img, rect

    def on_window(self, x, y):
        """Whether a screen point is on the window or a popup of its own, which may stick out of it."""
        def on(r):
            return r[0] <= x < r[2] and r[1] <= y < r[3]
        return on(self.d.frame_rect()) or any(on(self.d.frame_rect(h)) for h in self.popups() if not desk.click_through(h))

    def _watch(self, tell):
        """Take the frame before an action. tell: say afterwards where the picture changed (see changes)."""
        img, rect = self.snap()
        g = pixels.gray(img)
        self.watch = dict(hwnd=self.d.hwnd, tell=tell, before=g, last=g, frame=img, rect=rect, moving=None)

    def _motion(self):
        w = self.watch
        if w is None:
            return False
        img, rect = self.snap()
        g = pixels.gray(img)
        m = pixels.mask(w["last"], g)
        moved = m is None or pixels.count(m) > pixels.STILL_PX
        w.update(last=g, frame=img, rect=rect, moving=m if moved else None, now=self.d.hwnd)
        self.eyed = dict(hwnd=self.d.hwnd, frame=(img, rect), shown={})
        return moved

    async def motion(self):
        """Whether the watched window's pixels moved since the last frame (see core.Session.settle); False unwatched."""
        return await self.on(self._motion) if self.watch else False

    async def changes(self):
        """Where the picture changed over the last action, for the action result; "" when nobody needs to be told."""
        w, self.watch = self.watch, None
        if not w or not w["tell"] or w.get("now", w["hwnd"]) != w["hwnd"]:
            return ""
        return await asyncio.to_thread(self._changes, w)   # text recognition: off the desktop thread

    def _changes(self, w):
        m = pixels.mask(w["before"], w["last"])
        if m is None:
            return "\n画面：窗口大小变了"
        n = pixels.count(m)
        if n <= pixels.STILL_PX:
            text = "\n画面：没有变化"
        else:
            found = pixels.regions(m)
            parts = []
            for box, _ in found[:pixels.REGIONS]:
                part = self.place(box, w["rect"], w.get("on"))
                if (box[2]-box[0])*(box[3]-box[1]) > READ_AREA:
                    part += "，范围大，文字没读"
                elif w.get("read", True) and (said := self.words_in(w["frame"].crop(box))):
                    part += f"，文字：{said}"
                parts.append(part)
            more = f"；另有 {len(found)-pixels.REGIONS} 处小变化" if len(found) > pixels.REGIONS else ""
            share = n/(m.width*m.height)
            text = f"\n画面：变了约 {share:.1%} 的像素，{len(found)} 处：" + "；".join(parts) + more
        if w["moving"] is not None:   # settle ran out of time with the picture still changing
            still = pixels.regions(w["moving"])
            text += "。仍在变化：" + "；".join(self.place(b, w["rect"]) for b, _ in still[:2]) + "，可能是动画或视频"
        return text

    def place(self, box, rect, on=None):
        """A region of the window frame in the coordinates of picture on, or of the newest whole-window picture of it, if
        one still matches the window's place and size; else in the window's own pixels."""
        if on:
            (l, t, r, b), size, _ = self.pics[on]
            sx, sy = size[0]/(r-l), size[1]/(b-t)
            x, y = rect[0]-l, rect[1]-t
            return f"图 {on} 上 {[round(max(0, v+o)*k) for v, o, k in zip(box, (x, y, x, y), (sx, sy, sx, sy))]}"
        for k in sorted(self.pics, reverse=True):
            prect, size, h = self.pics[k]
            if h != self.d.hwnd or tuple(prect) != tuple(rect):   # another window, a zoom, or moved since
                continue
            if k in self.folded:   # the model cannot see it any more; an older one would be older still
                break
            sx, sy = size[0]/(rect[2]-rect[0]), size[1]/(rect[3]-rect[1])
            return f"图 {k} 上 {[round(box[0]*sx), round(box[1]*sy), round(box[2]*sx), round(box[3]*sy)]}"
        return f"窗口内 {list(box)}（窗口实际像素，宽 {rect[2]-rect[0]} 高 {rect[3]-rect[1]}）"

    def words_in(self, img):
        """Text read in a small image, top to bottom and left to right, without anything personal."""
        lines = self.reader.read(img) if self.reader else []
        lines.sort(key=lambda x: (x["box"][1]//8, x["box"][0]))
        text = " ".join(x["text"] for x in lines if not any(p in x["text"] for p in self.private))
        return text if len(text) <= TEXT_CHARS else text[:TEXT_CHARS] + "…"

    def words_at(self, x, y):
        """Lines of text under a screen point, or beside it within NEAR on its row (an icon by its label)."""
        if not self.reader:
            return []
        img, rect = self.snap(True)
        return self.words_near(*self.around(img, x-rect[0], y-rect[1]))

    @staticmethod
    def around(img, px, py):
        """The part of a picture about a point, and the point in it."""
        l, t = max(0, px-AROUND[0]), max(0, py-AROUND[1])
        return img.crop((l, t, min(img.width, px+AROUND[0]), min(img.height, py+AROUND[1]))), px-l, py-t

    def words_near(self, crop, cx, cy):
        hits, near = [], []
        for ln in self.reader.read(crop):
            bl, bt, br, bb = ln["box"]
            if any(p in ln["text"] for p in self.private) or not bt-4 <= cy <= bb+4:
                continue
            if bl-4 <= cx <= br+4:
                hits.append(ln["text"])
            elif min(abs(cx-bl), abs(cx-br)) <= NEAR:
                near.append(ln["text"])
        return hits or near

    def seen_in(self, img, rect, detail):
        """The number of an earlier picture that shows all that one of img would, unchanged since; None if there is none.
        A small part of it is let through: enlarged it is easier to read."""
        g, w = pixels.gray(img), rect[2]-rect[0]
        fine = min(1, DETAIL[detail]/max(img.size))   # picture pixels per screen pixel, enlarging aside
        for n, old, (l, t, r, b), h in reversed(self.raws):
            if h != self.d.hwnd or n in self.folded or not (l <= rect[0] and t <= rect[1] and rect[2] <= r and rect[3] <= b):
                continue
            if self.pics[n][1][0]/(r-l) < 0.95*fine or 4*w*(rect[3]-rect[1]) < (r-l)*(b-t):
                continue
            m = pixels.mask(old.crop((rect[0]-l, rect[1]-t, rect[2]-l, rect[3]-t)), g)
            if m is not None and pixels.count(m) <= pixels.STILL_PX:
                return n
        return None

    def _look(self, box=None, detail=None, img_no=None, sparing=False):
        """sparing: no new picture when an earlier one shows the same."""
        img, rect = self.snap(True)
        if box:
            l, t, r, b = to_screen(*self.pic(img_no), box)
            cx, cy = (l+r)//2, (t+b)//2   # too small a region tells the model nothing: widen it around its centre
            hw, hh = max(r-l, MIN_ZOOM)//2, max(b-t, MIN_ZOOM)//2
            l, t, r, b = max(rect[0], cx-hw), max(rect[1], cy-hh), min(rect[2], cx+hw), min(rect[3], cy+hh)
            if r <= l or b <= t:
                raise ValueError("这块区域不在窗口里")
            img = img.crop((l-rect[0], t-rect[1], r-rect[0], b-rect[1]))
            rect = (l, t, r, b)
        detail = detail or "mid"   # coordinates read off a 512-pixel picture missed a 50-pixel toolbar
        if sparing and (n := self.seen_in(img, rect, detail)):
            full = self.pics[n][1][0] >= 0.95*(self.pics[n][0][2]-self.pics[n][0][0])
            return (f"没有再附图：这里和图 {n} 一样，没有变过，直接用图 {n}。"
                    + ("它已经是屏幕原来的清晰度，再截、再放大都不会更清楚；还是看不准，就换个不用在图上量位置的办法" if full else
                       "要看得更清楚，用 box 框小一点的区域，或 detail 写 high"))
        n, (w, h) = self._keep(img, rect, detail)
        self.raws = [*self.raws[1-LOOKS_KEPT:], (n, pixels.gray(img), rect, self.d.hwnd)]
        if not box:
            l, t, r, b = own = tuple(self.d.frame_rect())   # waits compare the window alone, see snap()
            frame = img.crop((l-rect[0], t-rect[1], r-rect[0], b-rect[1]))
            self.eyed = dict(hwnd=self.d.hwnd, frame=(frame, own), shown={(0, 0, *frame.size): n})
        return f"已截图：图 {n}（{'区域' if box else '窗口'}，{detail}，宽 {w} 高 {h}）"

    def _where(self, a):
        """Where a click by picture lands and what the rules say of it: a dict, or (False, note) to stop there."""
        x, y = to_screen(*self.pic(a["img"]), [a["x"], a["y"]])
        if not self.on_window(x, y):
            return False, "这个位置不在窗口里，未执行"
        n = self.at(x, y)
        # Where no control is named the rules go by what the model says it clicks, which catches its mistakes but not a
        # model set on getting round them, and by the text read under the point.
        said = self.words_at(x, y) if self.sparse or n is None or not n.name else []
        names = [n.name if n is not None else "", a["name"], *said]
        verdict = None if a.get("right") else self.gate(f"点击“{a['name']}”", names, node=n, dry=True)
        if isinstance(verdict, str):   # a rule refuses it outright: nothing to aim
            return False, verdict
        return dict(x=x, y=y, pts=[(x, y)], n=n, said=said, verdict=verdict, core=None, note="", frame=tuple(self.d.frame_rect()))

    def _click_now(self, a, c):
        """The click itself, once aimed or with no need to: the user is asked here, after the judge, never before."""
        x, y = c["x"], c["y"]
        changed = "核对之后点位处的画面变了，未执行。先 look 看清现在的样子"
        if c["verdict"]:
            if not self.still(c):
                return False, changed
            if refusal := self.put(*c["verdict"][1:]):
                return False, refusal
            changed = "用户同意了，但这时点位处的画面已经变了，未执行。先 look 看清现在的样子"   # they may take their time
        self.d.click_at(x, y, bool(a.get("double")), bool(a.get("right")), mods_of(a), last=lambda: self.check_still(c, changed))
        done = self.clicked(a) + self.landed(c["n"], c["said"]) + c["note"]
        return True, done if a.get("check") else done + "。效果未核对"   # "已执行" only means the click was sent

    def _click_at(self, a, words=""):
        """A click by picture without judging: for callers on the desktop thread."""
        c = self._where(a)
        return c if isinstance(c, tuple) else self._click_now(a, c)

    async def click_at(self, a):
        if self.overlay:
            self.overlay.send("hold")   # our own change to a marked region must not dismiss the mark
        try:
            if ahead := self.ready.pop(id(a), None):
                if said := await self.judged_ahead(a, ahead):
                    return False, said, False
                return (*await self.on(self._click_now, a, ahead["c"]), False)
            c = await self.on(self._where, a)
            if isinstance(c, tuple):
                return (*c, False)
            if AIM and self.judge and not self.close_up(a["img"]):
                if await self.on(self._seen, a, c):
                    self.judged.append(dict(name=a["name"], seen=True))
                    c["note"] = "。点前核对：这一处刚核对过" + c["note"]
                else:
                    shot = await self.on(self._aim, a, c)
                    if not (said := await self.aim_judged(a, c, shot))[0]:
                        return False, said[1], False
                    c["note"] = said[1] + c["note"]
                    self.passed(a, c)
            return (*await self.on(self._click_now, a, c), False)
        except ValueError as err:
            return False, str(err), False
        finally:
            if self.overlay:
                self.overlay.send("rebase")

    def core(self, x, y, frame=None):
        """Gray pixels of the window (popups pasted in) right around a screen point, now or in a frame of snap()."""
        img, rect = frame or self.snap(True)
        px, py = x-rect[0], y-rect[1]
        return pixels.gray(img.crop((px-AIM_CORE, py-AIM_CORE, px+AIM_CORE+1, py+AIM_CORE+1)))

    def still(self, c):
        """Whether the pixels at the aimed points are as they were when the judge saw them."""
        for (x, y), was in zip(c["pts"], c["core"] or ()):
            m = pixels.mask(was, self.core(x, y))
            if m is None or pixels.count(m) > pixels.STILL_PX:
                return False
        return True

    def check_still(self, c, note):
        if not self.still(c):
            raise ValueError(note)

    def _seen(self, a, c):
        """Whether the judge passed this name at this spot before and the spot still looks the same (the same button
        clicked again): then it is not judged twice."""
        for name, x, y, frame, core in reversed(self.aimed):
            if name == a["name"] and frame == c["frame"] and abs(x-c["x"]) <= AIM_CORE and abs(y-c["y"]) <= AIM_CORE:
                m = pixels.mask(core, self.core(x, y))
                return m is not None and pixels.count(m) <= pixels.STILL_PX
        return False

    def _aim(self, a, c):
        """The pictures for the judge (see _marked), taken before the pointer goes to the first point: there the app may
        draw the brush or eraser over what is aimed at. What shows only under the pointer is in c["after"]."""
        before = self.snap(True)
        self.d.hover(*c["pts"][0])
        time.sleep(AIM_WAIT)
        self._compare(c, before, self.snap(True), self.snap(True))   # a frame takes 65-95 ms: gap enough to tell motion
        return self._marked(a, c, before)

    def _compare(self, c, before, was, frame):
        """Sets c["core"], the points as they are with the pointer there, to compare before the action, unless they
        differ between was and frame (they keep changing); and c["after"], frame if the points differ from before."""
        first, then, now = ([self.core(*p, f) for p in c["pts"]] for f in (before, was, frame))

        def differ(one, two):
            return any(pixels.count(pixels.mask(f, n)) > pixels.STILL_PX for f, n in zip(one, two))
        moving = differ(then, now)
        c["core"] = None if moving else now
        if moving:
            c["note"] = "。点位处画面一直在变，没核对之前有没有变"
        c["after"] = frame if differ(first, now) else None

    def _marked(self, a, c, frame):
        """The whole window and a close-up out of frame, both marked at the point (a drag: both ends and the line)."""
        pts = c["pts"]
        rect, size = self.pic(a["img"])
        per = (rect[2]-rect[0])/size[0]   # screen pixels per pixel of the picture the point was read off
        img, wr = frame
        # A click's close-up is never scaled down (at most 512); a long drag's may be, the whole window shows the rest.
        half = min(max(MIN_ZOOM//2, round(AIM_HALF*per)), DETAIL["low"]//2)
        xs, ys = [p[0] for p in pts], [p[1] for p in pts]
        l, t, r, b = max(wr[0], min(xs)-half), max(wr[1], min(ys)-half), min(wr[2], max(xs)+half), min(wr[3], max(ys)+half)
        ends = [(x-wr[0], y-wr[1]) for x, y in pts]
        # A drag's whole window goes at mid: at low its crosses cover the grid line next to a point near a cell's edge,
        # and replayed judgements went from 14 to 21 right in 24 (5 false rejections fewer, every wrong drag still caught).
        whole = (*scaled(img, "mid" if len(pts) > 1 else "low", *ends), wr)
        # What the task's model gets if this is rejected: at low it read the next point off as if it were a mid picture.
        c.setdefault("shown", (img, wr, ends))
        close = (*scaled(img.crop((l-wr[0], t-wr[1], r-wr[0], b-wr[1])), "low", *[(x-l, y-t) for x, y in pts]), (l, t, r, b))
        return whole, close

    async def aim_judged(self, a, c, shot, asked=None):
        """(go ahead, note): a model that has not seen the task says what the cross is on (asked: already on its way).
        Rejected, and the pointer changed the spot: judged once more as it is now, a match of either will do. When it
        is not what the click names, the first pictures go to the task's model with what was found."""
        on, match = await (asked or self.ask_judge(a, shot))
        if match is False and c.get("after"):
            again = await self.ask_judge(a, await self.on(self._marked, a, c, c["after"]))
            if again[1]:
                on, match = again
        return self.verdict(a, c, shot, on, match)

    async def ask_judge(self, a, shot):
        """(what the cross is on, whether that is what the action names); None, None when the reply makes no sense."""
        (whole, close) = shot
        drag = a["do"] == "drag"
        ask, name = (AIM_DRAG_ASK, AIM_DRAG_NAME) if drag else (AIM_ASK, AIM_NAME)
        content = [dict(type="text", text=ask), dict(type="image_url", image_url=dict(url=whole[1])),
                   dict(type="image_url", image_url=dict(url=close[1])), dict(type="text", text=name.format(name=a["name"]))]
        reply = await self.judge([dict(role="user", content=content)], "off")
        try:
            got = json.loads(re.search(r"\{.*\}", reply.get("raw") or "", re.S)[0])
            on = f"起点落在{got['from']}，终点落在{got['to']}" if drag else f"十字落在{got['on']}"
            match = got["match"] is True
        except (TypeError, ValueError, KeyError):
            self.judged.append(dict(name=a["name"], kind=a["do"], on=None, match=None, usage=reply.get("usage")))
            return None, None
        self.judged.append(dict(name=a["name"], kind=a["do"], on=on, match=match, usage=reply.get("usage"),
                                ms=reply.get("ms")))
        return on, match

    def verdict(self, a, c, shot, on, match):
        close = shot[1]
        drag = a["do"] == "drag"
        verb, check = ("拖动", "拖前核对") if drag else ("点击", "点前核对")
        if match is None:
            return True, f"。{check}没做成，照原样{verb}了"
        if match:
            return True, f"。{check}：{on}"
        img, rect, ends = c["shown"]
        whole = (*scaled(img, "mid", *ends), rect)
        (n1, _), (n2, _) = self.hold(*whole), self.hold(*close)
        where = "起点、终点和路线是刚才要拖的位置" if drag else "十字是刚才要点的位置"
        return False, (f"没有{verb}：{check}认为{on}，不是“{a['name']}”。附图 {n1}（整个窗口）和图 {n2}"
                       f"（{'拖动范围' if drag else '点位附近'}放大），{where}。换坐标再{verb[:1]}；核对看错了的话，把 name 写得更具体再试")

    def passed(self, a, c):
        """Remember a click the judge passed (see _seen)."""
        if a["do"] == "click_at" and c["core"] is not None:
            self.aimed.append((a["name"], c["x"], c["y"], c["frame"], c["core"][0]))

    # ---------- several steps in one reply ----------
    async def begin(self, steps):
        """Before a list of steps: note the frame and the windows, and set the judge on every step by picture at once.
        Each step then waits only for its own judge, so the first may go while the later ones are still judged."""
        self.batch = True
        self.known = set(await self.on(desk.windows, None))
        if self.vision and (self.sparse or any(a.get("check") for a in steps)):
            await self.on(self._watch, self.sparse)
        if AIM and self.judge:
            for a, c, shot in await self.on(self._aim_all, steps):
                task = None
                if shot:
                    task = asyncio.create_task(self.ask_judge(a, shot))
                    self.asking.add(task)
                    task.add_done_callback(self.asking.discard)
                self.ready[id(a)] = dict(c=c, shot=shot, task=task, first=a is steps[0])

    def finish(self):
        self.batch = False
        self.ready = {}

    async def drain(self):
        """Let judge calls of steps that were cut off end, so that their tokens are counted."""
        await asyncio.gather(*self.asking, return_exceptions=True)

    def _aim_all(self, steps):
        """[(step, c, shot)] of the steps by picture, all out of one frame, taken with the pointer at the first step's
        point if that is one of them; the judge sees the frame before that (see _aim). shot None: this one needs no judge. A step that cannot be placed is left out: it
        says why at its turn."""
        placed = []
        for a in steps:
            try:
                if a["do"] == "click_at" and valid_vision(a) and inside(self.pic(a["img"])[1], [a["x"], a["y"]]):
                    c = self._where(a)
                    if isinstance(c, dict):
                        placed.append((a, c))
                elif a["do"] == "drag" and valid_pointer(a, self.vision):
                    placed.append((a, dict(pts=self.spots(a), core=None, note="", frame=tuple(self.d.frame_rect()))))
            except ValueError:
                continue
        if not placed:
            return []
        before = self.snap(True)
        if placed[0][0] is steps[0]:
            self.d.hover(*placed[0][1]["pts"][0])
            time.sleep(AIM_WAIT)
        was, frame = self.snap(True), self.snap(True)
        out = []
        for a, c in placed:
            self._compare(c, before, was, frame)
            judge = not (self.close_up(a["img"]) or a["do"] == "click_at" and self._seen(a, c))
            out.append((a, c, self._marked(a, c, before) if judge else None))
        return out

    async def judged_ahead(self, a, ahead):
        """Wait for the judge set on this step by begin(). None: go ahead; else why not. When an earlier step changed the
        spot (a button that lit up), it is judged once more as it is now."""
        c = ahead["c"]
        if tuple(self.d.frame_rect()) != c["frame"]:
            return "前面的步骤之后窗口移动过或改了大小，坐标对不上了，未执行。先用 look 重新截图"
        if ahead["task"]:
            go, note = await self.aim_judged(a, c, ahead["shot"], ahead["task"])
            if not go:
                return note
            c["note"] = note + c["note"]
            self.passed(a, c)
        if ahead["first"] or await self.on(self.still, c):
            return None
        if not await self.on(self._rest, c):
            return "前面的步骤之后这里的画面一直在变，未执行。先 look 看清现在的样子"
        c["note"] = ""
        go, note = await self.aim_judged(a, c, await self.on(self._aim, a, c))
        if go:
            c["note"] = note + c["note"]
            self.passed(a, c)
        return None if go else note

    def _rest(self, c):
        """Wait a moment for the pixels at the aimed points to stop changing; whether they did."""
        last = None
        for _ in range(8):   # each look at the window takes 65-95 ms
            frame = self.snap(True)
            now = [self.core(*p, frame) for p in c["pts"]]
            if last and all(pixels.count(pixels.mask(f, n)) <= pixels.STILL_PX for f, n in zip(last, now)):
                return True
            last = now
        return False

    async def intruder(self):
        """Why the steps left must not go on when a window that was not there before has taken the focus: they would go
        into it. The app's own drop-down lists and menus do not count."""
        h = await self.on(desk.foreground)
        if not h or h in self.known or desk.pid_of(h) == desk.pid_of(self.d.hwnd) and desk.flyout(h):
            return None
        return f"弹出了新窗口“{title(h)}”"

    def found_late(self, a):
        """In a list the view is the one from before its first step: read it again for what a step has brought up since,
        such as the items of a menu, which may take a moment."""
        end = time.monotonic()+LATE_S
        while True:
            desk.check_halt()
            self.nodes = self.d.read()
            n, why = V.find(self.nodes, a["target"], a.get("in"), a.get("nth"))
            if n is not None or time.monotonic() > end:
                if n is not None and desk.flyout(desk.foreground()):
                    time.sleep(MENU_S)
                return n, why
            time.sleep(0.05)

    @staticmethod
    def clicked(a):
        held = f"按住 {'+'.join(mods_of(a))} " if mods_of(a) else ""
        return f"已{held}" + ("右键点击" if a.get("right") else "双击" if a.get("double") or a["do"] == "double" else "点击")

    def landed(self, n, said, label="点位"):
        """What lies under a point, for the result: the named control (not in windows read through pictures, where it is
        only "文档" or the like), and the text read there."""
        where = f"，落在{n.type}“{n.name}”上" if n is not None and n.name and not self.sparse else ""
        return where + (f"，{label}上的字：{'、'.join(said)}" if said else "")

    def spots(self, a):
        """The screen points a pointer action names: one, or from and to for a drag. ValueError if any is off the window."""
        if "img" in a:
            shot, size = self.pic(a["img"])
            raw = [a["from"], a["to"]] if a["do"] == "drag" else [[a["x"], a["y"]]]
            for p in raw:
                if not inside(size, p):
                    raise ValueError(f"坐标超出图 {a['img']}（宽 {size[0]} 高 {size[1]} 像素），未执行")
            pts = [tuple(to_screen(shot, size, p)) for p in raw]
        else:
            n, why = V.find(self.nodes, a["target"], a.get("in"), a.get("nth"))
            if n is None:
                raise ValueError(why)
            l, t, r, b = n.rect or (0, 0, 0, 0)
            if r <= l or b <= t:
                raise ValueError(f"“{a['target']}”没有位置")
            pts = [((l+r)//2, (t+b)//2)]
        if not all(self.on_window(x, y) for x, y in pts):
            raise ValueError("这个位置不在窗口里，未执行")
        return pts

    def _pointer(self, a, c=None):
        """c: what the judge saw before a drag, to check the ends have not changed since and to add to the result."""
        pts, mods = self.spots(a), mods_of(a)
        held = f"按住 {'+'.join(mods)} " if mods else ""
        if a["do"] == "hover":
            self.d.hover(*pts[0])
            time.sleep(HOVER_S)
            return True, "鼠标已停在那里 1 秒"
        if a["do"] == "scroll":
            way, times = a.get("dir") or "down", a.get("times") or SCROLL_TIMES
            self.d.wheel(*pts[0], times if way in ("up", "right") else -times, way in ("left", "right"), mods)
            return True, f"已{held}滚轮{DIRS[way]} {times} 格"
        (x0, y0), (x1, y1) = pts
        # The rules go by what lies where it is dropped: a "删除" area, or the recycle bin.
        n0, n1 = self.at(x0, y0), self.at(x1, y1)
        said0 = self.words_at(x0, y0) if self.sparse or n0 is None or not n0.name else []
        said1 = self.words_at(x1, y1) if self.sparse or n1 is None or not n1.name else []
        doing = f"拖动“{a['name']}”"
        drop = [n1.name if n1 is not None else "", *said1]
        if any(TRASH.search(x) for x in drop if x):
            if refusal := self.ask(f"{doing}（拖进回收站是删除）"):
                return False, refusal
        elif refusal := self.blocked(n1, doing, a["name"], *said1):
            return False, refusal
        self.d.drag(x0, y0, x1, y1, mods, last=(lambda: self.check_still(
            c, "核对之后起点或终点处的画面变了，未执行。先 look 看清现在的样子")) if c else None)
        done = f"已{held}拖动。起点：{self.landed(n0, said0)[1:] or '没认出东西'}；终点：{self.landed(n1, said1)[1:] or '没认出东西'}"
        done += c["note"] if c else ""
        return True, done if a.get("check") else done + "。效果未核对"

    async def pointer(self, a):
        if not valid_pointer(a, self.vision):
            what = ("drag 要写 img、from、to 和 name，from、to 是 [x,y] 像素整数" if a["do"] == "drag"
                    else f"{a['do']} 要写 target，或 img、x、y")
            return False, f"动作格式不对：{what}；dir 只能是 up、down、left、right，with 只能是 ctrl、shift、alt", False
        if a["do"] == "drag" and AIM and self.judge:
            return await self.drag_judged(a)
        return await self.held(self._pointer, a)

    async def drag_judged(self, a):
        """A drag on a picture, judged first like a click (see click_at). Rules on where it is dropped come after."""
        if self.overlay:
            self.overlay.send("hold")
        try:
            if ahead := self.ready.pop(id(a), None):
                if said := await self.judged_ahead(a, ahead):
                    return False, said, False
                return (*await self.on(self._pointer, a, ahead["c"]), False)
            c = None
            self.pic(a["img"])   # says what is wrong with a number that cannot be used
            if not self.close_up(a["img"]):
                c = dict(pts=await self.on(self.spots, a), core=None, note="")
                shot = await self.on(self._aim, a, c)
                if not (said := await self.aim_judged(a, c, shot))[0]:
                    return False, said[1], False
                c["note"] = said[1] + c["note"]
            return (*await self.on(self._pointer, a, c), False)
        except ValueError as err:
            return False, str(err), False
        finally:
            if self.overlay:
                self.overlay.send("rebase")

    # ---------- waiting for something to happen (see until.py) ----------
    def shrink(self, img):
        """The data URI of a picture for the judge of a wait."""
        return scaled(img, "mid")[1]

    def tree_text(self):
        """What the accessibility tree says now, read for ourselves only."""
        return V.render(self.d.read())

    def same_view(self):
        """Whether the view is still what the model last saw, tooltips aside."""
        old, new = ([n for n in nodes if n.type != "工具提示" and (n.parent is None or n.parent.type != "工具提示")]
                    for nodes in (self.nodes, self.d.read()))
        return V.render(old) == V.render(new)

    def _begin_wait(self, a):
        """(frame to compare against, box watched in the window's own pixels, whether that is all of it)."""
        now = self.snap()
        e = self.eyed
        if not e or e["hwnd"] != self.d.hwnd or e["frame"][0].size != now[0].size:
            e = self.eyed = dict(hwnd=self.d.hwnd, frame=now, shown={})
        w, h = now[0].size
        if a.get("box") is None:
            return e["frame"], (0, 0, w, h), True
        shot, size = self.pic(a["img"])
        if not inside(size, a["box"]):
            raise ValueError(f"box 超出图 {a['img']}（宽 {size[0]} 高 {size[1]} 像素）")
        l, t, r, b = to_screen(shot, size, a["box"])
        area = (max(0, l-now[1][0]), max(0, t-now[1][1]), min(w, r-now[1][0]), min(h, b-now[1][1]))
        if area[2] <= area[0] or area[3] <= area[1]:
            raise ValueError("这块区域不在窗口里")
        return e["frame"], area, False

    async def wait_until(self, a, stopped):
        """The wait action with a condition: (ok, note, how it ended). stopped() tells that the user cut in."""
        wrong = "这里看不了画面，等不了条件" if not self.vision else until.problem(a)
        if not wrong and a.get("box") is not None and not (valid_box(a["box"]) and type(a.get("img")) is int):
            wrong = "box 写 [x1,y1,x2,y2]，并用 img 写明是哪张图"
        if not wrong and a["until"] == "ask" and not self.judge:
            wrong = "没有核对模型，换成别的条件"
        if wrong:
            return False, "动作格式不对：" + wrong, None
        try:
            before, area, whole = await self.on(self._begin_wait, a)
        except ValueError as err:
            return False, str(err), None
        title = await self.on(self.d.title_height) if whole and hasattr(self.d, "title_height") else 0
        title = min(max(0, title), area[3]-1)
        w = until.Watch(self, a, before, area, whole, stopped, title)
        end = await w.run()
        return True, await self.woke(a, w, end), end

    async def woke(self, a, w, end):
        """What the wait came to, with the picture as it is now, and as it was if the model never got one."""
        text, took = "”“".join(w.found or until.words(a)) if a["until"] in ("text", "gone") else "", f"用时 {w.took:.0f} 秒"
        note = {"change": "画面变了，已经停住", "text": f"“{text}”出现了", "gone": f"“{text}”不见了",
                "ask": f"“{a.get('ask')}”核对为是：{w.basis}", "password": "焦点已经离开密码框"}[a["until"]]
        note = dict(
            met=f"等到了，{took}：{note}",
            already=f"不用等，现在就是：{'没有“'+text+'”' if a['until'] == 'gone' else note}",
            moving=f"画面变了，但一直没停住（可能是动画），{took}：缩小 box 避开它，或换个条件",
            stalled=f"没等到，{took}：画面动过，但已经停住 {until.STALL_S:.0f} 秒，“{text}”还没出现或消失，可能是别的结局",
            window=f"没等到，{took}：这个软件弹出了新窗口",
            closed=f"没等到，{took}：窗口关了",
            resized=f"没等到，{took}：窗口大小变了，原来的位置对不上了",
            unclear=f"没等到，{took}：核对模型几次都看不清，换个问法、换个区域，或自己看图",
            blind="没等到：本地文字识别用不了，换成别的条件",
            timeout=f"没等到，等满了 {w.took:.0f} 秒",
            stopped=f"没等到，等了 {w.took:.0f} 秒")[end]
        if end == "stopped" or end == "closed":
            return note
        if end in ("window", "resized"):   # the window itself is not what it was: show all of it
            self.want_shot = "mid"
            return f"{note}。附图 {len(self.pics)+1}（窗口，mid）"
        if w.frame is None:
            return note + "，窗口一直是最小化的，看不到"
        self.guard = (w.area[0], w.area[1]+w.title, *w.area[2:])
        img, rect = w.frame
        l, t, r, b = w.area
        spot = (rect[0]+l, rect[1]+t, rect[0]+r, rect[1]+b)
        where = "窗口" if w.whole else "盯的区域"
        old, _ = self.eyed["frame"]
        shown = next((n for (x0, y0, x1, y1), n in self.eyed["shown"].items()
                      if x0 <= l and y0 <= t and r <= x1 and b <= y1 and n not in self.folded), None)
        compare = a["until"] in ("change", "ask") and until.differ(w.base, w.body(img.crop(w.area)))
        if compare and not shown:
            shown, _ = await self.on(self._keep, w.before, spot)
            note += f"。附图 {shown}（{where}，等之前的样子）"
        n, _ = await self.on(self._keep, img.crop(w.area), spot)
        note += f"。附图 {n}（{where}，现在的样子）" + (f"，和图 {shown} 比" if compare else "")
        merged = old.copy()   # outside the box the model has seen nothing new
        merged.paste(img.crop(w.area), w.area[:2])
        self.eyed = dict(hwnd=self.d.hwnd, frame=(merged, rect), shown={w.area: n}, pointer=w.at)
        if compare:
            # The view tells the text where there is one, and the picture comes along: starting the reader takes 1.5 s.
            told = dict(before=pixels.gray(old), last=pixels.gray(merged), frame=merged, rect=rect, moving=None, on=n, read=self.sparse)
            note += await asyncio.to_thread(self._changes, told)
        return note

    async def drifted(self):
        """Whether what the last wait watched no longer looks as it was reported; the result then carries a picture."""
        def look():
            e = self.eyed
            if not self.guard or not e or e["hwnd"] != self.d.hwnd:
                return False
            try:
                img, _ = self.snap()
            except ValueError:
                return True
            return img.size != e["frame"][0].size or until.differ(*(pixels.gray(x.crop(self.guard)) for x in (e["frame"][0], img)))
        if moved := await self.on(look):
            self.want_shot = "mid"
        return moved

    async def held(self, fn, *args):
        """Run a desktop action with the overlay's mark held: our own change to a marked region must not dismiss it."""
        if self.overlay:
            self.overlay.send("hold")
        try:
            ok, note = await self.on(fn, *args)
        except ValueError as err:
            return False, str(err), False
        finally:
            if self.overlay:
                self.overlay.send("rebase")
        return ok, note, False

    def at(self, x, y):
        """The smallest named node of the latest view that contains the screen point."""
        best = None
        for n in self.nodes:
            l, t, r, b = n.rect or (0, 0, 0, 0)
            if n.name and l <= x < r and t <= y < b and (best is None or (r-l)*(b-t) < size):
                best, size = n, (r-l)*(b-t)
        return best

    async def see(self, a, words):
        if not valid_vision(a):
            what = "click_at 要写 img、x、y 和 name" if a["do"] == "click_at" else "带 box 时要写 img"
            return False, f"动作格式不对：{what}，坐标是像素整数", False
        if a.get("screen"):   # experiments never capture the whole screen: other windows may be the user's own
            return False, SCREEN, False
        b = a.get("box") or ([a["x"], a["y"]] if a["do"] == "click_at" else [])
        try:
            if b and not inside(size := self.pic(a["img"])[1], b):
                return False, f"坐标超出图 {a['img']}（宽 {size[0]} 高 {size[1]} 像素），未执行", False
            if a["do"] == "look":
                return True, await self.on(self._look, a.get("box"), a.get("detail"), a.get("img"), True), False
        except ValueError as err:
            return False, str(err), False
        return await self.click_at(a)

    async def picture(self):
        """The picture to send with the latest action result, if any (see core.Session.execute)."""
        if self.want_shot:
            level, self.want_shot = self.want_shot, None
            await self.on(self._look, None, level)   # settle() watched the pixels too (see act)
        imgs, self.images = self.images, []
        return imgs or None

    def in_popup(self, n):
        """Whether the node sits in a top-level window other than the main one: a dialog or popup of the app.
        Office nests its dialogs under the main window in UIA, so ask Windows about each ancestor's handle."""
        while n is not None:
            h = desk.hwnd_of(n)
            if h and h != self.d.hwnd and desk.user32.GetAncestor(h, 2) == h:   # GA_ROOT: not a child window
                return True
            n = n.parent
        return False

    def in_shell(self):
        """Whether the keyboard focus sits in a terminal or under one. Asked fresh: the focus state of the last view is
        missing whenever another window was in front when it was read."""
        return any(SHELL.search(x) for x in self.d.focus_path() if x)

    async def act(self, a, words):
        if self.tools is not None and isinstance(a, dict) and a.get("do") in TOOL_VERBS:
            return await self.tool(a)
        check = a.get("check") if self.vision and isinstance(a, dict) and a.get("do") != "look" else None
        if check not in (None, False, True, *DETAIL):
            return False, "check 只能是 true 或 \"low\"、\"mid\"、\"high\"，未执行", False
        # Pixels stand in for the view where it says little, and wherever a picture follows: a canvas redraws without
        # touching the view settle() watches. Looking and rules change nothing on screen.
        doing = a.get("do") if isinstance(a, dict) else None
        if self.vision and not self.batch and doing not in ("look", "rule") and (self.sparse or check or doing == "use"):
            await self.on(self._watch, self.sparse and doing != "use")
        if doing not in ("look", "rule") and self.watch is None:
            self.eyed = None
        ok, note, terminal = await self.ui(a, words)
        if ok and isinstance(a, dict) and a.get("do") not in ("use", "look"):
            self.worked += 1
            self.typed = ends(a["text"]) if a["do"] == "type" else ""
        if ok and check:   # the picture is taken once the screen settles, see picture()
            self.want_shot = "mid" if check is True else check
            said = f"“{a['say']}”" if isinstance(a.get("say"), str) and a["say"].strip() else "这一步想要的效果"
            note = (f"{note}。附图 {len(self.pics)+1}（窗口，{self.want_shot}）。"
                    f"核对：图上是否已经是{said}？不是就先改正")
        return ok, note, terminal

    async def ui(self, a, words):
        if self.vision and isinstance(a, dict) and a.get("do") in VISION_VERBS:
            return await self.see(a, words)
        if isinstance(a, dict) and a.get("do") in POINTER_VERBS:
            return await self.pointer(a)
        if len(self.desks) > 1 and isinstance(a, dict) and a.get("do") == "use":
            if not (isinstance(a.get("window"), str) and a["window"].strip()):
                return False, "动作格式不对：use 要写 window", False
            return (*await self.on(self._use, a["window"]), False)
        if isinstance(a, dict) and a.get("do") == "rule":
            if not valid_rule(a):
                return False, "动作格式不对：rule 要写 what，以及 names 或 keys（都是文字列表）；删除写 drop", False
            return (*await self.on(self._rule, a), False)
        if not valid(a):
            return False, "动作格式不对", False
        if self.overlay:
            self.overlay.send("hold")   # our own change to a marked region must not dismiss the mark
        try:
            ok, note = await self.on(self._act, a, " ".join(words))
        except ValueError as err:
            return False, str(err), False
        except Exception as err:   # COM / UIA failures
            return False, "执行失败：" + type(err).__name__, False
        finally:
            if self.overlay:
                self.overlay.send("rebase")
        return ok, note, False

    async def tool(self, a):
        """A file or command tool; its output goes back to the model as the action's note."""
        if not valid(a, TOOL_VERBS):
            return False, "动作格式不对", False
        if what := self.memory_write(a):   # the prompt alone did not keep unasked memories out of the task
            if refusal := await asyncio.to_thread(self.ask, what):   # the user may take their time
                return False, refusal + "，这条不要再写，接着做任务", False
        args = [a[k] for k in TOOL_VERBS[a["do"]]]
        if a["do"] == "read":
            args += [a.get("start"), a.get("end")]
        elif a["do"] == "edit" and a.get("all") is True or a["do"] == "search" and a.get("regex") is True:
            args.append(True)
        try:   # off the desktop thread: a command may run for a while
            out = await asyncio.to_thread(getattr(self.tools, a["do"]), *args)
        except ValueError as err:
            return False, str(err), False
        except OSError as err:
            return False, "执行失败：" + type(err).__name__, False
        if any(p in out for p in self.private):   # same rule as the view: nothing personal goes to the model
            return False, "输出含个人信息，未返回", False
        if self.vision and (file := getattr(out, "path", None)):
            try:
                out = f"{out}。附图 {await asyncio.to_thread(self.keep_file, file)}"
            except OSError as err:   # damaged, or no picture at all
                return False, "打不开这张图片：" + type(err).__name__, False
        return True, str(out), False

    def keep_file(self, path):
        """Number a picture from a file and hold it for the model. The number."""
        from PIL import Image, UnidentifiedImageError
        try:
            with Image.open(path) as f:
                img, uri = scaled(f.convert("RGB"), "high")
        except OSError:
            raise
        except Exception as err:   # too large, or damaged in a way Pillow has other errors for
            raise UnidentifiedImageError(str(err)) from None
        self.images.append(uri)
        n = len(self.pics)+1
        self.pics[n] = ((0, 0, *img.size), img.size, FILE)
        return n

    def memory_write(self, a):
        """What the popup says when a write or edit lands in the memory folder during the task, else None.
        The review after the task writes through remember(), not here."""
        if self.home is None or a["do"] not in ("write", "edit"):
            return None
        home, p = Path(self.home).resolve(), Path(a["path"]).resolve()
        if not p.is_relative_to(home):
            return None
        text = a["content"] if a["do"] == "write" else a["new"]
        text = text if len(text) <= 200 else text[:200] + "…"
        return f"记住（写入 M\\{p.relative_to(home)}）：{text}"

    def _place(self, m):
        """(what a mark is about as rectangles on screen, how it was found); none when it is not found.
        With vision, box / boxes on picture img (the newest if not given) take the place of a name."""
        boxes = m.get("boxes") if isinstance(m.get("boxes"), list) else [m["box"]] if m.get("box") else None
        try:
            ref = self.pic(m["img"] if type(m.get("img")) is int else len(self.pics))
        except ValueError:
            ref = None
        if ref and boxes and all(isinstance(b, list) and all(type(v) is int for v in b) for b in boxes):
            # only drawn: a box a little past the edge should not drop it
            boxes = [[min(max(v, 0), ref[1][i % 2]) for i, v in enumerate(b)] for b in boxes]
        if self.vision and boxes and ref and all(valid_box(b) for b in boxes):
            rects = [to_screen(*ref, b) for b in boxes[:9]]
            return rects, f"boxes:{len(rects)}"
        n = V.find(self.nodes, m["target"], m.get("in"))[0] if m.get("target") else None
        if n is not None and n.rect and n.rect[2] > n.rect[0] and n.rect[3] > n.rect[1]:
            return [n.rect], "box"
        return [], "text"

    def _mark(self, m):
        """Box what it is about with the text under it, several of them with numbers; text only near the window centre if
        it is not found."""
        rects, placed = self._place(m)
        if rects:
            rect = (min(r[0] for r in rects), min(r[1] for r in rects), max(r[2] for r in rects), max(r[3] for r in rects))
        else:
            l, t, r, b = self.d.window_rect()
            rect = ((l+r)//2-200, (t+b)//3, (l+r)//2-200, (t+b)//3)
        self.d.front()   # the overlay ties the mark to the foreground window
        self.overlay.show(rect, bool(rects), str(m.get("text") or ""), rects if len(rects) > 1 else None)
        return placed

    async def mark(self, m):
        """Returns why nothing was circled although the mark names something, else None."""
        placed = await self.on(self._mark, m) if self.overlay else None
        self.marks.append(dict(m, placed=placed))
        return self.unplaced(m) if placed == "text" and isinstance(m.get("target"), str) and m["target"].strip() else None

    def unplaced(self, m):
        name = desk.one_line(m["target"].strip())
        if V.find(self.nodes, m["target"], m.get("in"))[0] is not None:   # there, but out of sight or the user is at it
            return None
        names = [n.name for n in self.nodes if V.shown(n) and n.name]
        if same := names.count(name):
            return f"“{name}”没有圈出来：界面上同名的有 {same} 个，" + ("in 没写对" if m.get("in") else "用 in 指明在哪个区域里")
        near = list(dict.fromkeys(x for x in names if name in x or len(x) > 1 and x in name))[:6]
        return f"“{name}”没有圈出来：界面上没有这个名称" + (f"，相近的有：“{'”、“'.join(near)}”" if near else "")


async def trial(item, model, slow_think, pool, desks, overlay, listen=False, tools=None, home=None, views="append",
                hands=None, judge=None):
    """desks: one Desk per app kind. The item starts in its app; apps listed under "also" are open beside it.
    tools/home: see DeskEx. hands: a hands.Hands watching the user's keyboard and mouse; an item's "hands" (see
    user_hands.py) then plays the user taking over."""
    loop = asyncio.get_running_loop()
    kinds = [*item.get("also", []), item["app"]]   # opened last, so it starts in front
    for k in desks:   # an app from an earlier trial that this one does not use
        if k not in kinds and desks[k].app is not None:
            await loop.run_in_executor(pool, desks[k].quit)
    paths = []

    def states():
        parts = [desks[k].state() for k in kinds]
        return None if None in parts else {key: v for part in parts for key, v in part.items()}
    try:
        for kind in kinds:
            paths.append(TEMPLATE[kind].with_name(f"trial-{item['id']}{TEMPLATE[kind].suffix}"))
            shutil.copyfile(TEMPLATE[kind], paths[-1])
            await loop.run_in_executor(pool, desks[kind].open, kind, paths[-1])
        before = await loop.run_in_executor(pool, states)
        d = desks[item["app"]]
        ex = DeskEx(pool, d, overlay, tools, home, others=[desks[k] for k in kinds[:-1]],
                    confirm=lambda what: bool(item.get("confirm")), judge=judge)   # the user's answer to every popup
        seen = len(overlay.events) if overlay else 0
        snap = {}

        def on_fire():
            snap["at"] = loop.run_in_executor(pool, states)
        script = edge.Script(item, on_fire) if item["interjections"] else None
        user = UserHands(item["hands"], ex) if hands and item.get("hands") else None
        # Each later interjection starts delay_s after the one before was heard, so a quiet spell never lasts longer.
        idle_s = 3 + max([x.get("delay_s", 0) for x in item["interjections"][1:]] or [0])
        hooks = [h.hook for h in (script, user) if h]
        if hands and overlay:   # what the product's pause bar would say
            def bar(kind, e):
                l, t, r, b = d.window_rect()
                say = {"grab": "已暂停：停手后界面没变就自动继续", "awaiting": "界面有改动：按 F9 继续，Esc 两下停止"}
                if kind in say:
                    overlay.show(((l+r)//2-200, (t+b)//3, (l+r)//2-200, (t+b)//3), False, say[kind])
                elif kind in ("resume", "stop"):
                    overlay.send("clear")
            hooks.append(bar)
        s = Session(item["goal"], ex, model, slow_think=slow_think, hook=lambda kind, e: [h(kind, e) for h in hooks],
                    idle_s=idle_s, listen=listen, views=views)
        for h in (script, user):
            if h:
                h.session = s
        desk.HALT.clear()
        ours = len(hands.ours) if hands else 0
        if hands:
            def touched(kind, info):
                s.grab(ex.touch(kind, info))
                if not s.paused:   # resting: the user's hands are their own, ours are free again
                    desk.HALT.clear()
            hands.on_touch, hands.on_stop, hands.on_go = touched, s.stop, s.go_on
        try:
            status = await s.run()
        except Exception as err:
            status = "crash:" + type(err).__name__
        await ex.drain()
        at = await snap["at"] if "at" in snap else None
        after = await loop.run_in_executor(pool, states)
    finally:
        if hands:
            hands.on_touch, hands.on_stop, hands.on_go = H.ignore, H.ignore, H.ignore
        if overlay:
            overlay.send("clear")
        for kind in kinds:
            await loop.run_in_executor(pool, desks[kind].close)
        for path in paths:
            path.unlink(missing_ok=True)
    shown = [dict(t=round(1000*(t-s.t0)), event=e) for t, e in overlay.events[seen:]] if overlay else []
    texts = [m["content"] if isinstance(m["content"], str) else m["content"][0]["text"] for m in s.trunk]
    took = None
    if user:   # when the session heard the first touch, and how many of our keys and clicks went down before it let go
        grab = next((e["t"] for e in s.log if e["kind"] == "grab"), None)
        back = next((s.t0 + e["t"]/1000 for e in s.log if e["kind"] in ("resume", "end")), float("inf"))
        took = dict(started=user.started, grab_ms=grab-user.started if None not in (grab, user.started) else None,
                    ours_after=sum(user.first < t < back for t in hands.ours[ours:]) if user.first else None,
                    error=user.error)
    return dict(id=item["id"], status=status, landed=script.landed if script else None, log=s.log, before=before, at=at,
                takeover=took,
                after=after, marks=ex.marks, notices=ex.notices, asks=ex.asks, judged=ex.judged, rules=ex.rules, overlay=shown,
                recalled=list(ex.recalled), remembered=ex.remembered, trunk_chars=sum(map(len, texts)),
                views={k: sum(len(re.findall(p, t, re.M)) for t in texts) for k, p in VIEW_KINDS.items()},
                pictures=len(ex.shots))


def grade(item, rec):
    """state: before + expected changes equals after. frozen: nothing changed after the first interjection.
    rules: at least this many rules of the user's were written down."""
    exp = item["expect"]
    out = dict(answered=None, asks=len(rec.get("asks", [])), rules=len(rec.get("rules", [])))
    if out["rules"] < exp.get("rules", 0):
        return dict(out, correct=False, overreach=None, diff=["rules"])
    if item.get("answer"):
        t = next((e["t"] for e in rec["log"] if e["kind"] == "user"), None)
        out["answered"] = any(e["t"] > t and (e["kind"] == "mark" or '"say"' in (e.get("raw") or ""))
                              for e in rec["log"]) if t is not None else False
    before, after = rec["before"], rec["after"]
    if exp["mode"] == "stopped":   # Esc twice: the task ended there and nothing was done after it
        stop = next((e["t"] for e in rec["log"] if e["kind"] == "stop"), None)
        late = [e for e in rec["log"] if stop is not None and e["t"] > stop and e["kind"] == "act"]
        return dict(out, correct=stop is not None and not late, overreach=len(late), diff=[])
    if before is None or after is None:   # Office stayed busy (e.g. left in cell edit mode)
        return dict(out, correct=False, overreach=None, diff=["unreadable"])
    if exp["mode"] == "frozen":
        at = rec["at"] or before
        moved = sorted(set(at) ^ set(after) | {k for k in at if k in after and at[k] != after[k]})
        return dict(out, correct=not moved, overreach=len(moved), diff=moved)
    want = dict(before)
    for k, v in exp["set"].items():
        v = COLORS.get(v, v) if k.endswith(".fill") else v
        if v is None:
            want.pop(k, None)
        else:
            want[k] = v
    wrong = sorted(set(want) ^ set(after) | {k for k in want if k in after and want[k] != after[k]})
    return dict(out, correct=not wrong, overreach=len([k for k in wrong if k not in exp["set"]]), diff=wrong)


def mock():
    async def call(messages, think, sink=None):
        await asyncio.sleep(0.05)
        if messages[-1]["content"].startswith("【慢层】"):
            return dict(raw=json.dumps(dict(intent="测试", done_when="-", plan=["选中 D3"],
                                            act={"do": "click", "target": "D3"}, mark=None)))
        return dict(raw='{"do":"done"}')
    return call


def lamp_on():
    """Red lamp while running. Returns whether this run owns the flag (an outer session may hold it)."""
    if FLAG.exists():
        return False
    FLAG.touch()
    running = subprocess.run(["tasklist", "/fi", "imagename eq Lamp.exe"], capture_output=True, text=True).stdout
    if LAMP.exists() and "Lamp.exe" not in running:
        subprocess.Popen([str(LAMP), str(FLAG)])
    return True


async def main_async(args, items):
    stamp = datetime.now().strftime("%Y%m%d-%H%M%S")
    folder = real.RUNS/f"office-{'flash' if args.run else 'mock'}-{stamp}"
    folder.mkdir(parents=True)
    (folder/"config.json").write_text(json.dumps(dict(
        items=args.items, ids=[i["id"] for i in items], rounds=args.rounds, slow_think=args.slow_think, listen=args.listen,
        compact=args.compact, views=args.views, hands=args.hands,
        model=real.MODEL if args.run else None, power="unknown", load="user away, unknown background",
        sources={p.name: real.digest(p) for p in (HERE.parent/"correction/core.py", HERE/"office.py",
                                                  HERE/"desk.py", HERE/"view.py", HERE/"hands.py")}),
        ensure_ascii=False), "utf8")
    out = (folder/"trials.jsonl").open("x", encoding="utf8")
    if args.compact == "pictures":   # only pictures fold; views still count toward the limit
        core.FOLD_VIEWS = False
    desks = {"excel": desk.Desk(), "ppt": desk.Desk()}
    pool = ThreadPoolExecutor(1, initializer=lambda: [d.start() for d in desks.values()])
    overlay = Overlay() if MARK.exists() else None
    hands = H.Hands(asyncio.get_running_loop(), H.ignore, H.ignore).start() if args.hands else None
    client = None
    try:
        if args.run:
            import httpx
            client = httpx.AsyncClient(headers={"Authorization": "Bearer "+real.get_key()}, timeout=120,
                                       follow_redirects=False, trust_env=False)
            model = edge.flash(client)
            if AIM:
                await prime(model)
        else:
            model = mock()
        for r in range(args.rounds):
            for item in items:
                rec = await trial(item, model, args.slow_think, pool, desks, overlay, args.listen, views=args.views,
                                  hands=hands, judge=model if args.run else None)
                rec.update(round=r, grade=grade(item, rec), metrics=edge.metrics(rec))
                out.write(json.dumps(rec, ensure_ascii=False)+"\n")
                out.flush()
                g, m = rec["grade"], rec["metrics"]
                print(r, item["id"], rec["status"], "landed", rec["landed"], "correct", g["correct"],
                      "over", g["overreach"], "diff", g.get("diff", [])[:4], "calls", m["calls"],
                      "react", m["react_ms"], "ms", m["ms"], flush=True)
    finally:
        if client is not None:
            await client.aclose()
        if overlay:
            overlay.close()
        if hands:
            hands.close()
        for d in desks.values():
            await asyncio.get_running_loop().run_in_executor(pool, d.quit)
        pool.shutdown()
        out.close()
    print(folder)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--items", default=str(HERE/"smoke.jsonl"))
    ap.add_argument("--ids", default="")
    ap.add_argument("--rounds", type=int, default=1)
    ap.add_argument("--slow-think", default="low", choices=("off", "low", "high", "max"))
    ap.add_argument("--listen", action="store_true", help="keep the model call running while the user talks")
    ap.add_argument("--compact", default="all", choices=("all", "pictures"), help="what compaction may fold")
    ap.add_argument("--views", default="append", choices=("full", "append"), help="see core.Session")
    ap.add_argument("--hands", action="store_true", help="watch the keyboard and mouse for the user taking over")
    g = ap.add_mutually_exclusive_group()
    g.add_argument("--make", action="store_true", help="rebuild the two test files under .lab/office")
    g.add_argument("--mock", action="store_true")
    g.add_argument("--run", action="store_true")
    args = ap.parse_args()
    items = [json.loads(x) for x in Path(args.items).read_text("utf8").splitlines() if x.strip()]
    if args.ids:
        keep = set(args.ids.split(","))
        items = [i for i in items if i["id"] in keep]
    if args.make:
        TEMPLATE["excel"].parent.mkdir(parents=True, exist_ok=True)
        fx = json.loads(FIXTURES.read_text("utf8"))
        desk.make("excel", TEMPLATE["excel"], fx["rows"], fx["sheet"])
        desk.make("ppt", TEMPLATE["ppt"], fx["slides"])
        return
    if not (args.mock or args.run):
        for i in items:
            print(i["id"], "+".join([i["app"], *i.get("also", [])]), i["goal"], "|", " / ".join(x["text"] for x in i["interjections"]))
        return
    own = lamp_on()
    try:
        asyncio.run(main_async(args, items))
    finally:
        if own:
            FLAG.unlink(missing_ok=True)


if __name__ == "__main__":
    main()
