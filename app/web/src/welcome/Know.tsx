import { MousePointer2 } from "lucide-preact";
import { useEffect, useState } from "preact/hooks";
import { settings } from "../link";
import { rich, t } from "../text";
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
    { name: "yield", tab: t("welcome.know.moveTab"), h: t("welcome.stops.title"), sub: t("welcome.know.moveAbout"), act: t("welcome.know.act"), then: t("bar.pause.touched") },
    { name: "stop", tab: "Esc", h: rich("welcome.know.stop", { key: <kbd>Esc</kbd> }), sub: t("welcome.know.stopAbout"), act: t("welcome.know.act"), then: t("state.stopped") },
    { name: `call ${twice ? "double" : "single"}`, tab: keyText(hotkey), h: rich(twice ? "welcome.know.callDouble" : "welcome.know.call", { key }), sub: t(twice ? "welcome.know.callDoubleAbout" : "welcome.know.callAbout"), act: "", then: t("bar.box.what") },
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
        <span class="hand mine"><MousePointer2 size={18} /><em>{t("welcome.know.me")}</em></span>
        <span class="hand yours"><i /><MousePointer2 size={18} /><em>{t("welcome.know.you")}</em></span>
        <div class="pill"><i /><span class="act">{act}</span><span class="then">{then}</span></div>
      </div>
      <h1>{h}</h1>
      <p class="sub">{sub}</p>
      <div class="dots">
        {things.map((t, i) => (
          <button key={t.name} type="button" class={i === at ? "now" : ""} aria-current={i === at} onClick={() => onGo(i)}><i onAnimationEnd={next} />{t.tab}</button>
        ))}
      </div>
      <Button look={all ? "primary" : "quiet"} class="next" onClick={all ? onDone : next}>{t("welcome.next")}</Button>
    </div>
  );
}
