import { useState } from "preact/hooks";
import { holdProblem, hotkeyProblem, settings } from "../link";
import type { HoldKey, Settings } from "../protocol";
import { Segments } from "../ui";
import { Group, Row } from "./parts";
import { save } from "./save";

type Hotkey = Settings["hotkey"];

const NAMES: Record<string, string> = {
  Space: "空格", PageUp: "Page Up", PageDown: "Page Down", Up: "↑", Down: "↓", Left: "←", Right: "→",
};

export const hotkeyText = (h: Hotkey) =>
  h.kind === "double" ? `双击 ${h.key}` : h.keys.split("+").map((k) => NAMES[k] ?? k).join(" + ");

/** What to hold to talk; null where that is not used. */
export const holdText = (h: HoldKey) => (h.kind === "key" ? "右 Ctrl" : h.kind === "combo" ? hotkeyText(h) : null);

/** The key's name in the settings, by its place on the keyboard: an input method hides what it would type.
 *  SettingsStore.cs has the same list. */
function nameOf(code: string) {
  const plain = /^(?:Key([A-Z])|Digit([0-9])|(F(?:[1-9]|1[0-9]|2[0-4])|Space|Insert|Home|End|PageUp|PageDown)|Arrow(Up|Down|Left|Right))$/.exec(code);
  return plain?.slice(1).find(Boolean);
}

function warning(h: Hotkey) {
  if (h.kind === "double") {
    if (h.key === "Alt") return "单按 Alt 会选中一些软件的菜单，双击时菜单可能会闪一下。";
    if (h.key === "Shift") return "单按 Shift 常用来切换中英文，连按五次还会打开 Windows 的粘滞键。";
    return null;
  }
  if (h.keys === "Ctrl+Space") return "Ctrl + 空格常被中文输入法用来切换中英文，可能没有反应，或者让输入法切换不了。";
  if (h.keys === "Alt+Space") return "Windows 用 Alt + 空格打开窗口菜单，设成快捷键后那个菜单可能打不开。";
  if (/^Ctrl\+[A-Z0-9]$/.test(h.keys)) return "Ctrl 加一个字母或数字，在很多软件里已有用途，例如 Ctrl + C 是复制。建议再加上 Alt 或 Shift。";
  return null;
}

/** `taken` is a combination that already does something else. */
export function Recorder({ keys, taken, onDone }: { keys: string | null; taken: string | null; onDone: (keys: string) => void }) {
  const [held, setHeld] = useState<string | null>(null);   // null while not recording
  const [problem, setProblem] = useState("");
  const stop = () => (setHeld(null), setProblem(""));

  function press(e: KeyboardEvent) {
    // Tab still leaves, so the keyboard cannot get stuck here.
    if (held === null || e.key === "Tab") return;
    e.preventDefault();
    if (e.key === "Escape") return stop();
    const mods = [e.ctrlKey && "Ctrl", e.altKey && "Alt", e.shiftKey && "Shift"].filter(Boolean).join("+");
    setHeld(mods);
    setProblem("");
    if (["Control", "Alt", "Shift", "Meta"].includes(e.key)) return;
    const key = nameOf(e.code);
    const all = `${mods}+${key}`;
    if (e.metaKey) setProblem("带 Win 键的组合大多被 Windows 占用，请换一个。");
    else if (!key) setProblem("这个键不能用。可以用字母、数字、F1–F24、空格、方向键、Insert、Home、End 和翻页键。");
    else if (!e.ctrlKey && !e.altKey) setProblem("要和 Ctrl 或 Alt 一起按，否则平时打字就会触发。");
    else if (all === taken) setProblem("这个组合已经用在另一个快捷键上，请换一个。");
    else if (all === "Alt+F4") setProblem("Alt + F4 用来关闭窗口，请换一个。");
    else {
      stop();
      onDone(all);
    }
  }

  return (
    <div class="recorder">
      <button type="button" class={`field ${held === null ? "" : "recording"}`} aria-label={`组合键，${keys ? hotkeyText({ kind: "combo", keys }) : "还没有设置"}，按回车后录入`}
        onClick={() => setHeld("")} onBlur={stop} onKeyDown={press}
        onKeyUp={(e) => held !== null && (e.preventDefault(), setHeld([e.ctrlKey && "Ctrl", e.altKey && "Alt", e.shiftKey && "Shift"].filter(Boolean).join("+")))}>
        {held === null ? (keys ? hotkeyText({ kind: "combo", keys }) : "点这里录入") : held ? `${held.replaceAll("+", " + ")} + …` : "请按组合键"}
      </button>
      <span role="status" class={problem ? "bad" : "faint"}>{problem || (held === null ? "" : "按 Esc 取消")}</span>
    </div>
  );
}

function HoldGroup() {
  const { hotkey, mic: { hold } } = settings.value!;
  const [kind, setKind] = useState(hold.kind);
  const change = (to: HoldKey) => void save({ mic: { hold: to } });
  return (
    <>
      <Group title="按住说话">
        <Row title="按住哪个键" about="按住时说话，松开后文字放进输入框，改好再发送">
          <Segments label="按住说话的键" value={kind}
            options={[{ value: "key", text: "右 Ctrl" }, { value: "combo", text: "组合键" }, { value: "off", text: "不用" }]}
            onChange={(v) => {
              setKind(v);
              // Choosing "combo" changes nothing until one was recorded.
              if (v !== "combo") change({ kind: v });
            }} />
        </Row>
        {kind === "combo" && (
          <Row title="组合键" about="要包含 Ctrl 或 Alt">
            <Recorder keys={hold.kind === "combo" ? hold.keys : null} taken={hotkey.kind === "combo" ? hotkey.keys : null}
              onDone={(keys) => change({ kind: "combo", keys })} />
          </Row>
        )}
      </Group>
      {holdProblem.value && <p class="warn" role="alert">{holdProblem.value}</p>}
      <p class="aside">
        {hold.kind === "key" && "按住右 Ctrl 约 0.4 秒后开始。这期间按了别的键就不算，所以右 Ctrl + C 这类组合照常能用。"}
        也可以在状态条上按住输入框或麦克风图标说话。
      </p>
    </>
  );
}

export function HotkeySection() {
  const { hotkey, mic: { hold } } = settings.value!;
  // Choosing "combo" changes nothing until one was recorded.
  const [combo, setCombo] = useState(hotkey.kind === "combo");
  const warn = combo === (hotkey.kind === "combo") ? warning(hotkey) : null;
  return (
    <>
      <p class="lead">在任何软件里按快捷键，都会打开状态条的输入框，输入框开着时再按一次就收起。助手正在工作时，它会先暂停，等你说完再继续。</p>
      <Group>
        <Row title="现在的快捷键"><strong>{hotkeyText(hotkey)}</strong></Row>
        <Row title="方式">
          <Segments label="快捷键的方式" value={combo ? "combo" : "double"}
            options={[{ value: "double", text: "双击一个键" }, { value: "combo", text: "组合键" }]}
            onChange={(v) => {
              setCombo(v === "combo");
              if (v === "double" && hotkey.kind === "combo") void save({ hotkey: { kind: "double", key: "Ctrl" } });
            }} />
        </Row>
        {combo ? (
          <Row title="组合键" about="要包含 Ctrl 或 Alt。Ctrl + 空格常被输入法占用，不建议用。">
            <Recorder keys={hotkey.kind === "combo" ? hotkey.keys : null} taken={hold.kind === "combo" ? hold.keys : null} onDone={(keys) => void save({ hotkey: { kind: "combo", keys } })} />
          </Row>
        ) : (
          <Row title="双击哪个键" about="很快地连按两下">
            <Segments label="双击哪个键" value={hotkey.kind === "double" ? hotkey.key : "Ctrl"}
              options={(["Ctrl", "Alt", "Shift"] as const).map((k) => ({ value: k, text: k }))}
              onChange={(key) => void save({ hotkey: { kind: "double", key } })} />
          </Row>
        )}
      </Group>
      {hotkeyProblem.value && <p class="warn" role="alert">{hotkeyProblem.value}</p>}
      {warn && <p class="warn">{warn}</p>}
      <HoldGroup />
      <p class="aside">停止任务用状态条上的停止键，或双击 Esc。这两个不能改。</p>
      <p class="aside">在以管理员身份运行的软件里，双击和按住单个键可能没有反应，这是 Windows 的限制。可以点任务栏右下角的 SightPilot 图标打开输入框。</p>
    </>
  );
}
