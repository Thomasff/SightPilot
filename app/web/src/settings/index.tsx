import { signal } from "@preact/signals";
import { Bell, ChartColumn, FolderCheck, Info, Keyboard, KeyRound, PanelTop, Plus, Shield, X } from "lucide-preact";
import { useEffect } from "preact/hooks";
import { request, settings, updates } from "../link";
import { company, deepSeek, mainInUse, spaced } from "./services";
import type { Page } from "../protocol";
import { Button, Segments } from "../ui";
import { AboutSection } from "./about";
import { BarSection } from "./bar";
import { HotkeySection } from "./hotkey";
import { KeySection } from "./key";
import { Aside, Group, Row, Toggle } from "./parts";
import { change, notice, save } from "./save";
import "./settings.css";
import { UsageSection } from "./usage";

const SECTIONS = {
  bar: { name: "界面", Icon: PanelTop, Body: BarSection },
  hotkey: { name: "快捷键", Icon: Keyboard, Body: HotkeySection },
  notify: { name: "通知和麦克风", Icon: Bell, Body: NotifySection },
  key: { name: "模型 API", Icon: KeyRound, Body: KeySection },
  usage: { name: "用量", Icon: ChartColumn, Body: UsageSection },
  folders: { name: "信任的文件夹", Icon: FolderCheck, Body: FoldersSection },
  privacy: { name: "隐私", Icon: Shield, Body: PrivacySection },
  about: { name: "关于", Icon: Info, Body: AboutSection },
};
/** Kept while the user looks at another page. */
const open = signal<keyof typeof SECTIONS | null>(null);

/** The manager window's page of settings. */
export function SettingsPage({ page }: { page: Page }) {
  const { hasKey } = settings.value!.model;
  // Without a key nothing else matters yet.
  const at = open.value ?? (hasKey ? "bar" : "key");
  const { name, Body } = SECTIONS[at];
  useEffect(() => {
    if (page.tab === "key") open.value = "key";
  }, [page]);
  // Stays put when the first key is saved, and tells nothing old when the page is opened again.
  useEffect(() => {
    open.value ??= at;
    return () => void (notice.value = null);
  }, []);
  return (
    <div class="settings">
      <nav aria-label="设置分类">
        {Object.entries(SECTIONS).map(([id, s]) => (
          <button key={id} type="button" aria-current={id === at ? "page" : undefined}
            onClick={() => ((open.value = id as typeof at), (notice.value = null))}>
            <s.Icon size={16} />
            {s.name}
            {id === "key" && !hasKey && <span class="tag warn">未填</span>}
            {id === "about" && updates.value?.latest && <span class="tag accent">有新版本</span>}
          </button>
        ))}
      </nav>
      <div class="scroll" key={at}>
        <div class="body">
          {at !== "about" && <h2>{name}</h2>}
          <Body />
        </div>
      </div>
      <Notice />
    </div>
  );
}

function Notice() {
  const n = notice.value;
  return (
    <div class="notice" role="status">
      {n && (
        <div class={n.bad ? "glass bad" : "glass"}>
          <span>{n.text}</span>
          {n.undo && <Button onClick={() => void save(typeof n.undo === "function" ? n.undo() : n.undo!)}>撤销</Button>}
          <Button look="quiet" icon={<X size={14} />} label="关闭提示" onClick={() => (notice.value = null)} />
        </div>
      )}
    </div>
  );
}

function NotifySection() {
  const { notify, mic } = settings.value!;
  return (
    <>
      <Group title="Windows 通知">
        <Toggle title="任务完成时" about="只在你离开电脑一分钟以上时发" on={notify.done} onChange={(done) => void save({ notify: { done } })} />
        <Toggle title="需要你回答时" about="助手停下来等你回答，而你离开了一分钟以上" on={notify.needed} onChange={(needed) => void save({ notify: { needed } })} />
      </Group>
      <Group title="麦克风">
        <Toggle title="一直听" about="没有任务时也听，不用按键就能说。听到的话会转成文字发到云端，旁人说的也可能包含在内" on={mic.enabled} onChange={(enabled) => void save({ mic: { enabled } })} />
      </Group>
      <Aside more={<p>也可以点状态条上的麦克风开关。按住哪个键说话，在“快捷键”里设置。第一次说话要等几秒载入识别模型，之后约占 1.5 GB 内存。</p>}>
        关着也能按住说话。录音在这台电脑上转成文字，不上传。
      </Aside>
    </>
  );
}

function FoldersSection() {
  const { trustedDirs: dirs, commands } = settings.value!;
  const add = () => change(async () => {
    const dir = await request("host.pick-folder", {});
    const now = settings.value!.trustedDirs;
    if (dir && !now.some((d) => d.toLowerCase() === dir.toLowerCase()))
      await request("settings.set", { patch: { trustedDirs: [...now, dir] } });
  });
  return (
    <>
      <p class="lead">助手读写这些文件夹里的文件时，不再每次问你。里面的子文件夹也算。</p>
      <Group>
        {dirs.map((dir) => (
          <Row key={dir} title={<span class="path">{dir}</span>} about={/^[a-z]:\\$/i.test(dir) && <span class="bad">这是整个磁盘，建议只信任需要的文件夹</span>}>
            <Button look="quiet" aria-label={`不再信任 ${dir}`}
              onClick={() => void save({ trustedDirs: dirs.filter((d) => d !== dir) }, { text: `不再信任 ${dir}`, undo: () => ({ trustedDirs: [...settings.value!.trustedDirs, dir] }) })}>移除</Button>
          </Row>
        ))}
        {dirs.length === 0 && <Row title="还没有信任的文件夹" about="助手要读写文件时会先问你" />}
      </Group>
      <Button icon={<Plus size={16} />} onClick={() => void add()}>添加文件夹</Button>
      <Aside more={<p>给对话选工作区时，也会把它加到这里。移除只是取消信任，不会删除里面的文件。</p>}>只添加你放心让助手改动的文件夹。</Aside>
      <Group title="运行命令">
        <Row title="什么时候问你" about={commands === "auto" ? "只查看信任的文件夹和系统状态的直接运行，删除、安装、向外发送这类一定问你，其余先由模型检查，拿不准的问你" : "每一条命令都等你同意"}>
          <Segments label="运行命令时什么时候问你" value={commands} onChange={(commands) => void save({ commands })}
            options={[{ value: "auto", text: "自动审查" }, { value: "ask", text: "每条都问" }]} />
        </Row>
      </Group>
      {commands === "auto" && <p class="aside">自动审查能挡住大部分误操作，但不能保证全部挡住。命令以你的 Windows 账户运行，能做你能做的事。</p>}
    </>
  );
}

function PrivacySection() {
  const { model } = settings.value!;
  const main = mainInUse(model), { quick } = model;
  const to = company(main?.url ?? deepSeek.url);
  return (
    <>
      <h3>会发到云端的</h3>
      <p>任务进行时，助手会把屏幕截图、窗口里的文字和你说的话发给你设置的主模型（{to}），它才知道该怎么操作。屏幕上看得到的内容都可能包含在内，比如聊天记录、邮件或客户资料。这次对话的内容和有关的记忆也会一起发。</p>
      <p>没有任务时不会截图。没开“一直听”，后台也没有工作在做的话，这时不会发送任何内容。</p>
      <p>助手在后台读写文件时，会把读到的文件内容发给模型，主要的操作做完后也会继续，直到这项工作做完或你让它停下。</p>
      <p>开着“一直听”时，没有任务也会听。听到的人声先在这台电脑上转成文字，录音不上传；文字会发到云端，用来判断是不是在叫助手。旁人说的话和视频里的声音也可能这样发出去。别的软件在录音时，例如语音输入或开会，它先不听。不想被听到时，点状态条上的麦克风，就能关掉“一直听”。</p>
      <p>助手要运行命令时，如果设置的是自动审查，会把你在这次任务里说的话、你定的规则、命令和它要运行的脚本内容发给模型检查。命令的输出会发给助手用的模型。</p>
      <p>服务商怎么处理收到的内容，以它的隐私政策为准。</p>
      {quick?.url && <p>你另外设置了快速模型。给对话起标题、判断听到的话是不是在叫助手、审查命令时，相关文字会发给{spaced(company(quick.url))}（<span class="path">{quick.url}</span>），不发截图。</p>}
      <p>检查更新要能连上 GitHub，连不上时请先处理好网络问题。这时只查有没有新版本，不发送上面这些内容。自动检查可以在“关于”里关掉。</p>
      <h3>只保存在这台电脑上的</h3>
      <p>对话的文字历史、记忆、设置，以及加密后的密钥。没有另外的云端备份。</p>
      <p>助手做的每一步，包括在后台做的，也会记下来，方便中断后接着做，里面有它读过的文件内容。它改文件之前还会留一份原来的，30 天内可以撤回。这些都没有加密，删除对话时一起删掉。</p>
      <p>模型的用量也存在本机，只记数字、时间、用处和模型，不记内容。删除对话后用量仍会保留，可以在“用量”里清空。</p>
      <h3>不保存的</h3>
      <p>截图用完就丢，不会存成文件。</p>
      <h3>别人看不到 SightPilot 的窗口</h3>
      <p>状态条、标注和这个窗口不会出现在截图里。你自己截图、录屏或共享屏幕时，也拍不到它们。</p>
      <h3>删除历史</h3>
      <p>点窗口上方的“对话”，可以删除一条内容、一个对话，或者全部。标题默认是你说的第一句话，删掉那句话时标题不会跟着变，需要的话右键点对话改名。</p>
    </>
  );
}
