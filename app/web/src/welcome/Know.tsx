import { MousePointer2 } from "lucide-preact";
import { useEffect, useState } from "preact/hooks";
import { settings } from "../link";
import { Button } from "../ui";
import { keyText } from "../ui/keys";
import { Keys } from "./parts";

/** What else there is to know, each shown on a small screen. They follow one another by themselves, over and over, until
 *  the user goes on; with reduced motion they stand still. How long each takes is in welcome.css. */
export function Know({ at, onGo, onDone }: { at: number; onGo: (to: number) => void; onDone: () => void }) {
  const { hotkey } = settings.value!;
  const twice = hotkey.kind === "double";
  const key = <Keys text={keyText(hotkey)} />;
  const things = [
    { name: "yield", tab: "你一动", h: "你一动，我就停手", sub: "键盘鼠标都算。你停一会儿，我就接着做。", act: "点击“5”", then: "停手后自动继续" },
    { name: "stop", tab: "Esc", h: <>连按两下 <kbd>Esc</kbd>，我马上停下</>, sub: "做到哪一步都行。", act: "点击“5”", then: "已停止" },
    { name: `call ${twice ? "double" : "single"}`, tab: keyText(hotkey), h: twice ? <>双击 {key} 打开，再双击收起</> : <>按 {key} 打开，再按收起</>, sub: `不用时我缩成一小条。收起后，${twice ? "再双击" : "再按"}就回来。`, act: "", then: "想让我做什么？" },
  ];
  const { name, h, sub, act, then } = things[at];
  const [told, setTold] = useState(at);   // the last of them they came to
  useEffect(() => setTold((n) => Math.max(n, at)), [at]);
  const next = () => onGo((at + 1) % things.length);
  const all = told === things.length - 1;
  return (
    <div class={`words know ${name}`} key={at}>
      <div class="screen" aria-hidden="true">
        <div class="app"><b />{Array.from({ length: 12 }, (_, i) => <i key={i} />)}</div>
        <span class="hand mine"><MousePointer2 size={18} /><em>我</em></span>
        <span class="hand yours"><i /><MousePointer2 size={18} /><em>你</em></span>
        <div class="pill"><i /><span class="act">{act}</span><span class="then">{then}</span></div>
      </div>
      <h1>{h}</h1>
      <p class="sub">{sub}</p>
      <div class="dots">
        {things.map((t, i) => (
          <button key={t.name} type="button" class={i === at ? "now" : ""} aria-current={i === at} onClick={() => onGo(i)}><i onAnimationEnd={next} />{t.tab}</button>
        ))}
      </div>
      <Button look={all ? "primary" : "quiet"} class="next" onClick={all ? onDone : next}>下一步</Button>
    </div>
  );
}
