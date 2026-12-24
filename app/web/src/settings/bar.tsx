import { ChevronDown, Mic, RotateCcw, Square } from "lucide-preact";
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import { WIDTH } from "../bar/width";
import { request, settings } from "../link";
import type { BarField, BarPosition, Settings } from "../protocol";
import { Button, Dot, phaseNames, Segments } from "../ui";
import { Aside, Group, Row, Toggle } from "./parts";
import { change, save } from "./save";

type Bar = Settings["bar"];
type Colored = keyof Bar["colors"];

type Field = { field: BarField; title: string; about: string; sample: string };

const ON_BAR: Field[] = [
  { field: "action", title: "当前动作", about: "正在点哪里、输入什么。关掉后显示这一步或这次任务的名字", sample: "点击“C4”" },
  { field: "say", title: "模型的说明", about: "模型边做边写的话，可能比较啰嗦。打开后工作时状态条会变宽", sample: "先找到备注那一列，再逐行填写。" },
];

const IN_PANEL: Field[] = [
  { field: "step", title: "计划步骤", about: "做到第几步，一共几步", sample: "第 2/4 步" },
  { field: "target", title: "目标窗口", about: "正在操作哪个窗口", sample: "预算.xlsx" },
  { field: "tps", title: "生成速度", about: "模型每秒写出多少 token。只反映写得快慢，不含等它开口的时间", sample: "85 tok/s" },
  { field: "elapsed", title: "已用时间", about: "这次任务花了多久", sample: "1:24" },
  { field: "tokens", title: "token 用量", about: "这次任务一共用了多少，输入有多少命中了缓存", sample: "1.8 万 token · 命中 82%" },
];

const COLORED: Colored[] = ["working", "asking", "paused", "done", "error"];

const SPOTS = [
  ["top-left", "左上角"], ["top", "上方居中"], ["top-right", "右上角"],
  ["bottom-left", "左下角"], ["bottom", "下方居中"], ["bottom-right", "右下角"],
] as const;

// --bar-rgb of each theme. The page can only read the one in use, but a colour has to work in both.
const GROUNDS = { light: "#ffffff", dark: "#202125" };

/** WCAG contrast. A mark beside text needs 3. */
function contrast(a: string, b: string) {
  const light = (hex: string) => {
    const [r, g, b] = [1, 3, 5].map((i) => {
      const c = parseInt(hex.slice(i, i + 2), 16) / 255;
      return c <= 0.04045 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4;
    });
    return 0.2126 * r + 0.7152 * g + 0.0722 * b;
  };
  const [x, y] = [light(a), light(b)].sort((p, q) => q - p);
  return (x + 0.05) / (y + 0.05);
}

function hardToSee(color: string, theme: Bar["theme"]) {
  const bad = (["light", "dark"] as const).filter((t) => (theme === "system" || theme === t) && contrast(color, GROUNDS[t]) < 3);
  if (bad.length === 0) return null;
  return `在${bad.map((t) => (t === "light" ? "浅色" : "深色")).join("和")}状态条上不容易看清，建议换${bad.length === 2 ? "一个" : bad[0] === "light" ? "深一点的" : "浅一点的"}颜色`;
}

/** What stands beside the box in each state. */
const NOTES: Record<Colored, string> = { working: "整理报销表", asking: "等你回答", paused: "停手后自动继续", done: "完成", error: "出错了" };

/** A drawing of the bar, not the bar itself: it only has to show what the settings on this page do. */
function Preview({ bar, phase }: { bar: Bar; phase: Colored }) {
  const box = useRef<HTMLDivElement>(null);
  const [room, setRoom] = useState(600);
  useLayoutEffect(() => {
    const watch = new ResizeObserver(([e]) => setRoom(e.contentRect.width));
    watch.observe(box.current!);
    return () => watch.disconnect();
  }, []);

  const [v, h] = bar.position.at === "custom"
    ? [bar.position.y < 0.5 ? "top" : "bottom", bar.position.x < 1 / 3 ? "left" : bar.position.x > 2 / 3 ? "right" : undefined]
    : bar.position.at.split("-");
  const say = phase === "working" && bar.show.say;
  const brief = phase === "working" || phase === "paused" || phase === "done";
  const width = WIDTH[say ? "wide" : phase === "working" ? "work" : phase === "paused" ? "open" : phase === "done" ? "small" : "wide"];
  // Drawn as small as it takes to fit the widest bar, whatever is shown now, so that nothing changes its size but the bar.
  const fit = Math.min(1, room / WIDTH.wide);
  const look = { background: `rgb(var(--bar-rgb) / ${bar.opacity})`, zoom: bar.scale * fit };
  const figures = IN_PANEL.filter((f) => bar.show[f.field]);
  return (
    <div ref={box} class={`preview ${v} ${h ?? "middle"}`} role="img" aria-label={`状态条的样子：${phaseNames[phase]}`}
      style={Object.fromEntries(Object.entries(bar.colors).map(([k, c]) => [`--${k}`, c]))}>
      <div class="page">{[70, 92, 84, 40, 88, 76].map((w, i) => <i key={i} style={{ width: `${w}%` }} />)}</div>
      <div class="sample" style={{ ...look, width: `${width}px` }}>
        <div class={`line${brief ? " brief" : ""}`}>
          <Mic size={16} />
          <span class="ask">{phase === "asking" ? "打字回答" : phase === "done" ? "接着说" : "插话"}</span>
          <span class="note"><Dot phase={phase} /><span>{phase === "working" && bar.show.action ? ON_BAR[0].sample : NOTES[phase]}</span></span>
          {phase !== "done" && <Square size={13} fill="currentColor" />}
          {phase !== "done" && <ChevronDown size={17} />}
        </div>
        {say && <div class="say">{ON_BAR[1].sample}</div>}
      </div>
      {figures.length > 0 && (
        <div class="sample figures" style={{ ...look, width: `${WIDTH.wide}px` }}>{figures.map((f) => <span key={f.field}>{f.sample}</span>)}</div>
      )}
    </div>
  );
}

function PositionPicker({ position }: { position: BarPosition }) {
  const custom = position.at === "custom" ? position : null;
  return (
    <div class="place">
      <div class="screen" role="radiogroup" aria-label="状态条的位置">
        {SPOTS.map(([at, name]) => (
          <label key={at} class={at} data-hint={name}>
            <input type="radio" name="bar-position" aria-label={name} checked={position.at === at}
              onChange={() => void save({ bar: { position: { at } } })} />
            <i />
          </label>
        ))}
        {custom && (
          <i class="custom" style={{
            left: `clamp(16px, ${custom.x * 100}%, 100% - 16px)`,
            [custom.y < 0.5 ? "top" : "bottom"]: `${Math.min(custom.y, 1 - custom.y) * 100}%`,
          }} />
        )}
      </div>
      <span class="faint">{custom ? "你拖到的位置" : SPOTS.find(([at]) => at === position.at)![1]}</span>
      {custom && <Button icon={<RotateCcw size={14} />} onClick={() => void save({ bar: { position: { at: "top" } } })}>回到上方居中</Button>}
    </div>
  );
}

export function BarSection() {
  const saved = settings.value!.bar;
  // What a slider or the colour dialog is at while still being moved; saved when it is let go.
  const [draft, setDraft] = useState<Partial<Bar>>({});
  const [phase, setPhase] = useState<Colored>("working");
  const bar = { ...saved, ...draft };
  const commit = (patch: Partial<Bar>) => void save({ bar: patch }).then(() => setDraft({}));

  function slider(name: "scale" | "opacity", title: string, about: string, min: number, max: number) {
    const text = `${Math.round(bar[name] * 100)}%`;
    return (
      <Row title={title} about={about}>
        <input type="range" class="slider" aria-label={title} aria-valuetext={text} min={min} max={max} step={5} value={Math.round(bar[name] * 100)}
          onInput={(e) => setDraft({ [name]: e.currentTarget.valueAsNumber / 100 })}
          onChange={(e) => commit({ [name]: e.currentTarget.valueAsNumber / 100 })} />
        <output>{text}</output>
      </Row>
    );
  }

  return (
    <>
      <div class="showing">
        <Preview bar={bar} phase={phase} />
        <div class="showing-foot">
          <span class="faint">预览</span>
          <Segments label="预览哪种状态" value={phase} onChange={setPhase} options={COLORED.map((p) => ({ value: p, text: phaseNames[p] }))} />
        </div>
      </div>

      {([["状态条上显示", ON_BAR], ["展开对话后，在最下面一行显示", IN_PANEL]] as const).map(([title, fields]) => (
        <Group key={title} title={title}>
          {fields.map((f) => (
            <Toggle key={f.field} title={f.title} about={f.about} on={saved.show[f.field]}
              onChange={(on) => void save({ bar: { show: { [f.field]: on } } })} />
          ))}
        </Group>
      ))}
      <Aside more={<p>运行状态、停止、继续、麦克风和出错提示不能关掉，否则你看不出它在不在操作，也不好叫停。</p>}>有几样总会显示。</Aside>

      <Group title="样式">
        <Row title="深浅色" about="管理窗口也一起变">
          <Segments label="深浅色" value={saved.theme} onChange={(theme) => void save({ bar: { theme } })}
            options={[{ value: "system", text: "跟随系统" }, { value: "light", text: "浅色" }, { value: "dark", text: "深色" }]} />
        </Row>
        {slider("scale", "大小", "", 85, 130)}
        {slider("opacity", "不透明度", "调低后能透出下面的内容，文字不会变淡", 80, 100)}
        <Row title="位置" about="点一下示意图里的位置。也可以直接拖动状态条，它会记住。">
          <PositionPicker position={saved.position} />
        </Row>
      </Group>

      <Group title="状态颜色">
        {COLORED.map((p) => {
          const own = bar.colors[p];
          const { [p]: _, ...others } = saved.colors;
          return (
            <Row key={p} title={<span class="state"><Dot phase={p} />{phaseNames[p]}</span>}
              about={own && <span class="bad" role="status">{hardToSee(own, saved.theme)}</span>}>
              {saved.colors[p] && <Button look="quiet" label={`恢复“${phaseNames[p]}”的默认颜色`} icon={<RotateCcw size={14} />} onClick={() => commit({ colors: others })}>默认</Button>}
              <label class="swatch" data-hint="选颜色">
                <span style={{ background: own ?? `var(--${p})` }} />
                <input type="color" aria-label={`“${phaseNames[p]}”的颜色`}
                  value={own ?? getComputedStyle(document.documentElement).getPropertyValue(`--${p}`).trim()}
                  onClick={() => setPhase(p)}
                  onInput={(e) => setDraft({ colors: { ...saved.colors, [p]: e.currentTarget.value } })}
                  onChange={(e) => commit({ colors: { ...saved.colors, [p]: e.currentTarget.value } })} />
              </label>
            </Row>
          );
        })}
      </Group>

      <div class="reset">
        <span class="faint">显示内容、样式、位置和颜色都回到最初的样子</span>
        <Button icon={<RotateCcw size={14} />}
          onClick={() => void change(() => request("settings.reset-bar"), { text: "状态条已恢复默认。", undo: { bar: saved } })}>全部恢复默认</Button>
      </div>
    </>
  );
}
