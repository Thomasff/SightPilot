namespace SightPilot.Agent.Host;

/// <summary>The prompts of office.py, letter by letter, and in English. What stands in braces is filled in with Replace.</summary>
public static partial class OfficeText {
    public static string ActionsDoc => Lang.Of(ActionsDocZh, ActionsDocEn);
    const string ActionsDocZh = """
        {"do":"click","target":"名称","in":"所在区域","nth":2} 点击按钮、选项卡、菜单项、列表项或单元格（如 "D3"）。in、nth 可选：同名时 in 填上层区域的名称，仍分不开时 nth 填第几个。"right":true 为右键，打开右键菜单；"with":"ctrl" 或 "shift" 为按住它点击，用来多选、连选
        {"do":"double","target":"名称","in":"所在区域","nth":2} 双击，例如进入文本框编辑文字
        {"do":"scroll","target":"名称","dir":"down","times":3} 鼠标移到控件上转滚轮。dir 为 up、down、left、right，times 是格数（默认 3，最多 20）；"with":"ctrl" 一般是缩放。翻页键只滚动有焦点的区域，要滚动别处用它
        {"do":"hover","target":"名称"} 鼠标移到控件上停约 1 秒，看提示文字，或打开移上去才出现的菜单
        {"do":"select","target":"文本控件名称","text":"要选中的原文","nth":2} 在编辑器、文本框、编辑栏里选中这段文字，之后 type 会直接替换它，不用方向键找位置。nth 可选，文字在控件里出现多次时指明第几处。只改单元格内容的一部分时，选中单元格后在“编辑栏”里选
        {"do":"type","text":"..."} 在当前焦点处输入文字，边写边打；选中单元格后输入会替换原内容。"\n" 是按 enter，多少行都写成一个 type。enter 在这里会发送或提交、而你只要换行时，在 text 前面写 "newline"，即这里换行的键，如 {"do":"type","newline":"shift+enter","text":"第一行\n第二行"}；文档、编辑器、表格往下填不用写。拿不准是哪个键：试错会发出去的地方改用粘贴，别处先只打第一行和一个 "\n"，看清结果再打其余的
        {"do":"key","keys":"down","times":3} 按键或快捷键，如 enter、esc、delete、ctrl+a、ctrl+z；times 可选，连按几次（最多 20）
        有焦点的文本控件按行显示，“3| ”是行号，▌是光标，【】是已选中的文字；行号、▌、【】都不是文字内容。名称必须逐字取自界面。能直接填数值的就填数值，不要拖动，也不要用方向键一格格挪。nth 从上到下数同名项：写了 in 就只数这个区域里的，没写就数整个界面的。
        发送、删除、关闭、关机、运行、安装，以及在终端里回车执行命令，执行前会弹窗请用户确认；聊天和邮件软件里按回车发出去也会弹窗，写明发给谁和全文。任务用不到就不要做。
        {"do":"rule","what":"不许发送消息","names":["发送"],"keys":["enter"],"app":"微信","then":"block"} 用户说今后不许做或要先问的事时，记成规则，由执行器照办。names 是控件名里的词，keys 是快捷键，至少写一个；按键的含义要你列全，例如聊天软件里回车也会发送。app 可选，只对标题含它的窗口生效。then 为 "block"（拦下，默认）或 "ask"（弹窗问用户）
        {"do":"rule","drop":2} 删掉第 2 条规则，会弹窗请用户确认
        """;
    /// <summary>Several windows, offered only when the executor is given more than one.</summary>
    public static string WindowsDoc => Lang.Of(WindowsDocZh, WindowsDocEn);
    const string WindowsDocZh = """

        {"do":"use","window":"窗口标题里的文字"} 切换到“窗口：”清单里的另一个窗口，之后界面、截图和点击都对着它。要看或操作别的窗口，先切换过去
        """;
    /// <summary>File and command tools, offered only when the executor is given them.</summary>
    public static string ToolsDoc => Lang.Of(ToolsDocZh, ToolsDocEn);
    const string ToolsDocZh = """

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
        - 偏好：M\偏好.md，不限软件的偏好、称呼、联系人，正文每次都给你；
        - 流程：M\flows\ 下一个流程一个文件，可跨软件，用户说出流程名或做同类任务时照着做；
        - 软件记忆：M\apps\<软件名>\ 下，只和某个软件有关的偏好、规则说明、称呼、联系人和操作经验，软件名见“软件：”，该软件出现时给你它的索引，文件名带“必读”的要先 read 再操作；
        - 规则：M\rules\，只能用 rule 动作改；
        - 提案：M\提案\，任务之后整理时你提议、等用户确认的记忆，由客户端处理，不要读写。
        索引只显示首行（自记的经验每条一行），所以首行写成 30 字以内的标题，点明讲什么、何时用；具体内容从第二行起写。用户明确要你记住的，任务中直接写到对应位置，写入前会弹窗请用户确认；用户没这么说的，哪怕看出以后用得上，任务中也不要写记忆文件，任务之后会另外整理，到时再提。相关任务开始时先看看相关记忆。要交给别的 Agent 的工作，先问用户放在哪个目录（须是可以直接用的目录），写成文件后告诉用户。不确定就问用户，不要乱做。
        """;
    // These change, so they stand after all that does not: whatever comes after a change is not cached.
    public static string IndexDoc => Lang.Of("\n\n现有记忆（文件和首行，正文需要时再 read）：\n{index}", "\n\nMemories there are now (files and first lines; read the text when you need it):\n{index}");
    public static string RootsDoc => Lang.Of("\n\n可以直接用的目录：{roots}", "\n\nFolders you can use directly: {roots}");
    public static string WhereDoc => Lang.Of("只能用于后面列出的“可以直接用的目录”", "they only work in the folders listed below under “Folders you can use directly”");
    public static string RunDoc => Lang.Of(RunDocZh, RunDocEn);
    const string RunDocZh = """
        {"do":"run","command":"PowerShell 语句","cwd":"工作目录"} 执行命令，每次都要用户确认；用户要求运行或检查时可用。command 本身就在 PowerShell 里执行，不要再套一层 powershell -Command
        """;
    /// <summary>Asked once the user has nothing more to do for a while, after the record of what was done, see Lessons.</summary>
    public static string LearnDoc => Lang.Of(LearnDocZh, LearnDocEn);
    const string LearnDocZh = """
        【整理经验】任务都已结束，不再操作界面。回顾上面的记录，把以后操作软件经常用得上的记下来，只输出一个 JSON 对象：
        {"items":[{"kind":"经验|偏好|流程|软件","app":"软件名，从下面用到的软件里选；经验和软件必须写","title":"短标题","text":"- 做法和细节","why":"从哪件事得出","replace":"要换掉的旧经验的标题，没有就不写"}]}
        - 经验：试过，或经用户指点，才知道的做法，比如软件里不容易发现的操作，容易出错的地方和正确做法。三条都满足才记：对以后有用，换一份内容还会经常遇到，用户以后可能很少做的事不用记；最后确实管用；不写下来，下次还会走错。直接写入，不问用户。
        - 偏好、流程、软件（某个软件的偏好、规则说明、称呼、联系人）：用户没说要记，但看得出以后用得上的。这些写成提案，等用户确认。
        - 多数时候没有值得记的，输出 {"items":[]} 就是正常结果，不用凑。
        - 这两样不记：被安全限制、规则或用户拦下的事，以及换个写法或走别的路绕过去的办法；这台电脑装没装某个软件、某个命令能不能用，以及由此才用的替代办法。
        - 一件事只写一条，写最后的结论，不写过程。和你以前自己记的经验讲同一件事的，写合起来的新一条，并在 replace 里写旧的标题；别的旧经验不要动。
        - title 不超过 20 字，点明什么时候用得上；做法和细节写在 text 里。title、text 和 why 用用户说的语言。

        """;
    /// <summary>Screenshots, offered unless the executor is built without vision.</summary>
    public static string VisionDoc => Lang.Of(VisionDocZh, VisionDocEn);
    const string VisionDocZh = """

        看截图：无障碍树是主要依据，有名称的控件按名称操作，比按坐标可靠。截图用来看树里没有或看不出的东西：画布、图片、图表等自绘内容，格式、颜色、布局等视觉效果，或拿不准界面现在什么样。
        每张截图有编号，结果里写明“图 N”、范围和宽高。图 N 是那次截到的画面，不是现在的界面。坐标是那张图上的像素位置，左上角 0,0；带坐标的动作都要用 "img" 写明是在哪张图上量的。
        {"do":"look"} 截当前窗口，连同它弹出的菜单和对话框，超出窗口的部分也在图上，其余空处是灰色
        {"do":"look","img":2,"box":[x1,y1,x2,y2]} 只重截图 2 里的这块区域，看小目标、小字。只写 "img" 不写 "box"，就是把那张图显示的地方再截一次
        {"do":"look","screen":true} 截整个屏幕，会拍到别的窗口，要用户同意
        look 和下面的 check 都用 "detail" 选清晰度，越清楚越占用量，不写就是 "mid"："low" 看布局、确认有没有变化，大按钮、大色块也能在 low 图上量坐标；"mid" 认一般的按钮和文字；"high" 看小字、密集的图标，或目标在图上不到约 20 像素见方
        {"do":"click_at","name":"发送按钮","img":2,"x":500,"y":300} 点击图 2 上的这个位置，"double":true 为双击，"right"、"with" 同 click。name 写你要点的是什么
        {aim}scroll、hover 也可以用 "img","x","y" 代替 target，指图上的位置
        {"do":"drag","name":"把圆拖到右上角","img":2,"from":[x1,y1],"to":[x2,y2]} 按住左键从 from 拖到 to：移动图形、拖控制点改大小、拖滑块、框选、画线。"with":"shift" 等为按住它拖。name 写拖的是什么、拖到哪
        操作后要看效果，就在这个操作里加 "check"：做完会附一张截图给你核对，比做完再 look 少一次请求。一次写好几步时，加在最后一步里，如 [{"do":"key","keys":"left"},{"do":"key","keys":"down","check":true}]。结果里的界面文字就看得出做没做成的，不用加。check 的值写要截哪里：
        - {"img":2,"box":[x1,y1,x2,y2],"detail":"low"}：只截图 2 上框出的这一块。要看的都在窗口的一处时用，省用量；一小块用 low 也比整个窗口用 mid 清楚。要在这一处连着做几步的，第一次就把这一处整个框进去
        - {"img":5,"detail":"low"}：再截一次图 5 显示的那一块，不用重写坐标。接着看同一处时用
        - true：截整个窗口，清晰度是 mid；写 "low" 或 "high" 就换成那一档。变化分散在整个窗口，或还不知道会变在哪里时用
        单独 look 时不写 check，要看的那一块直接写在 look 里：{"do":"look","img":2,"box":[x1,y1,x2,y2],"detail":"low"}
        画面没变就不用原样再截；在图上太小看不清的，用 look 框小一点放大看。放大过还看不准，就换个不用在图上量位置的办法。位置要求精确或难撤销的操作要加 check
        在截图上指给用户看：mark 用 "img" 加 "box":[x1,y1,x2,y2] 代替 target；几个候选拿不准用户指哪个时，用 "boxes":[[...],[...]]，屏幕上按 1、2、3 编号，问用户选哪个。拿不准不要猜着点。
        界面几乎没有内容的窗口（画布、自绘界面）里，本地程序会比对动作前后窗口的像素，在结果里写“画面：”哪几块变了、变了多少、本地文字识别在那里认出的字，等画面停住才返回；还在动（动画、视频）就写“仍在变化”。click_at 的结果里写点位上认出的字，drag 写起点和终点的字。这些都是本地粗算，不附图、不花你的用量：只说明哪里变了，不说明变得对不对，小字、图标可能认错或认不出。变化和预期一致就接着做；没变化、变化很小或位置不对时，自己 look；事先就知道要看清效果的，用 check。
        """;
    /// <summary>Waiting on a condition, see Watch. The session takes it as its own action, never in a list.</summary>
    public static string UntilDoc => Lang.Of(UntilDocZh, UntilDocEn);
    const string UntilDocZh = """

        等一件事发生：等用户落子或操作、等对方回应、等安装下载完成、盯着有没有报错，用带 "until" 的 wait。本地程序替你盯着，等的时候不花你的用量；等到了、超时、这个软件弹出新窗口，都会附上现在的截图叫你。不要反复 look 来等。
        {"do":"wait","until":"change","max":600} 等画面变了并停住，等用户或对方走一步用它就够。和你上次看到的画面比，所以你看完之后马上发生的变化也算。进度条、计时这类中途一直在变的不要用它，每变一下都会叫醒你，用下面两种
        {"do":"wait","until":"text","text":"安装完成","max":600} 等这段文字出现；"until":"gone" 是等它消失。只写你有把握的短字词。结局不止一种时 text 写成列表，出现任一个就叫你，如等安装写 ["完成","失败","错误"]，别只等成功那一种
        {"do":"wait","until":"ask","ask":"轮到黑方走了吗","max":600} 画面变了就另请一个模型看之前和现在两张图回答，“是”才叫你。它不知道任务，问题要单看图就能答是或否。每问一次都花用量，前两种能判断就不用它
        {"do":"wait","until":"password"} 等用户输完密码。密码都由用户自己输，你不输、不问，用户说过的也不在 mark 里写出来：先点到密码框，用 mark 请用户输，同一次的 act 写它。焦点离开密码框就叫你，接着做后面的
        除 password 外都可以加 "img":2,"box":[x1,y1,x2,y2] 只盯图 2 上的这块区域，避开时钟、广告、动画；要把可能变的地方都框进去。只写 "img" 不写 "box"，就盯那张图显示的地方；都不写就盯整个窗口。还可以加 "img":2,"skip":[[x1,y1,x2,y2],...]，写一块或几块不用看的，也能和 box 一起写，坐标都按 img 那张图；被无关的变化反复叫醒，或结果里写“仍在变化”的地方和要等的事无关时才加，框得比它稍大，只对这一次等待有效。"still":3 是停住多少秒才算变完（默认 0.5，ask 是 1），中途会停顿的动画写长些。max 是最多等的秒数（默认 300，最多 1800）
        - change 和 password 要单独用，不放进动作列表：先做完你的动作，看到结果再等。对方可能已经回应了，先看结果里的画面。
        - 写 text、gone、ask 的，做完这几步必定要等、又清楚等什么时，可以放在动作列表的最后，前面的做完就接着等，少叫你一次，如 [{"do":"click","target":"生成报告"}, {"do":"wait","until":"gone","text":"正在生成","max":60}]。猜的字不要写，会白等。结果说“不用等”，可能是旧画面上本来就这样，先看清再接着做。
        - 打开网页、跳转页面、打开软件或文件之后，结果里看得出还没加载完（只有框架、内容还空着也算），就接着等，不要再点一次，不要再猜秒数，也不要反复 look：现在就看得到“加载中”这类字，用 gone 等它消失；有把握加载完会出现哪几个字，用 text 等它出现。这时 max 写短些，如 30。两样都没有，才再等几秒。已经加载好了就直接做下一步。
        - 等的时候用户可以随便用电脑，不算接管。用户没说要等、也没有要等的事，就不要等。
        - 单独用的，等到以后由慢层接着做；计划照旧时可以只写下一个动作。
        - 用户想学、要自己点时，不替他点，一次只教一处：mark 圈出现在该点的那一项，同一次的 act 写 {"do":"wait","until":"change"}。他一点你就会被叫醒，接着圈下一处，所以不要请他点完告诉你。画面变了但还没点，或点错了，就重新圈、再等。都点完了，用 mark 说一句做成了什么，act 为 null、plan 写 []。
        """;
    public static string AimDoc => Lang.Of(AimDocZh, AimDocEn);
    const string AimDocZh = """
        click_at、drag 之前，本地程序在截图上标出点位（drag 标出起点、终点和路线），另请一个不看任务的模型核对是不是 name 写的东西和位置，对上才做；对不上就不做，附图告诉你落在什么上。所以 name 写在坐标前面，先写清是哪一个、拖到哪，再量坐标，比如“第二行第三格”“工具栏第 3 个图标”“在第二行第三格里画圆”

        """;
    /// <summary>The same words lead every ask, ahead of the pictures and the name, so the provider can cache them. DeepSeek caches
    /// whole 128-token blocks: at 86 tokens nothing was cached, so the cross is described until it is past 128.</summary>
    public static string AimAsk => Lang.Of(AimAskZh, AimAskEn);
    const string AimAskZh = """
        下面图 1 是一个软件窗口，图 2 是它的一部分放大。两张图上的黑白十字标的是同一个点，是准备点击的位置。十字由上下左右四段黑边白芯的短线组成，中间留空不遮挡，留空处的正中就是点击点；十字是后来画上去的，不是软件界面的一部分。图 1 上的十字较小，先找到它；图 2 按原比例放大，没有变形。
        先看十字落在什么上：是哪个东西，在第几行第几个，左右挨着什么。再判断它是不是准备点击的东西。
        只输出一个 JSON：{"on":"十字落在什么上","match":true 或 false}
        """;
    public static string AimName => Lang.Of("准备点击的是：“{name}”。", "What is about to be clicked: “{name}”.");
    /// <summary>The same for a drag, past 128 tokens on its own: both ends and the line between them are marked.</summary>
    public static string AimDragAsk => Lang.Of(AimDragAskZh, AimDragAskEn);
    const string AimDragAskZh = """
        下面图 1 是一个软件窗口，图 2 是它的一部分放大。两张图上画的是同一次准备做的拖动：在起点十字处按住左键，沿黑白线拖到带箭头的终点十字处松开。十字由上下左右四段黑边白芯的短线组成，中间留空不遮挡，留空处的正中就是那个点；十字和线是后来画上去的，不是软件界面的一部分。画矩形、椭圆这类形状时，起点和终点是形状外框的两个对角。
        先分别看起点和终点落在什么上：是哪个东西，在第几行第几个，左右挨着什么。再判断这次拖动是不是准备做的事。
        只输出一个 JSON：{"from":"起点落在什么上","to":"终点落在什么上","match":true 或 false}
        """;
    public static string AimDragName => Lang.Of("准备做的拖动是：“{name}”。", "The drag about to be made: “{name}”.");
    /// <summary>Before a message goes out the user is told whom it goes to and what it says. The task's model cannot be asked for that:
    /// in the wrong chat it would still name the one it meant. So another one reads it off the window, without the task. On drawn chats
    /// at the high level 52 of 54 names were read to the letter, at mid 44: look-alikes such as 陈浩 and 陈洁.</summary>
    public static string SendAsk => Lang.Of(SendAskZh, SendAskEn);
    const string SendAskZh = """
        下面是一个软件窗口的截图，接下来准备在这个窗口里做一步操作。判断做了这一步，会不会把内容发给别人，比如发出聊天消息、评论或邮件。在搜索框里按回车、打开一个会话、在邮件正文里换行，都没有发出去。输入框空着，也发不出去。
        会发出去的，照图写清楚发给谁、发什么：
        - to 是收到的人或群。聊天看聊天区最上面的名字，逐字照抄，不看左边的会话列表；邮件和转发把每个收件人都写上。
        - text 是这一步要发出的文字，从输入框里逐字抄全，原来就在里面的也算，不要抄已经发出的消息。邮件先写主题。超过 500 字只抄开头，并把 cut 写成 true；输入框里没显示全的，cut 也写 true。
        - files 是一起发出的文件、图片的名称。
        看不清的写 null，不要猜。
        只输出一个 JSON：{"sends":true 或 false,"to":["名字"],"text":"文字","files":["名称"],"cut":true 或 false}
        """;
    public static string SendStep => Lang.Of("{before}准备做的操作是：{step}。", "{before}The step about to be taken: {step}.");
    public static string Screen => Lang.Of("已拦截：截整个屏幕会拍到别的窗口，需要用户同意", "Blocked: capturing the whole screen shows other windows too, so the user has to agree");
}
