import { ChevronDown, Mic, RotateCcw, Square } from "lucide-preact";
import { useEffect, useLayoutEffect, useRef, useState } from "preact/hooks";
import { WIDTH, widthOf } from "../bar/width";
import { request, settings } from "../link";
import type { BarField, BarPosition, Requests, Settings } from "../protocol";
import { t } from "../text";
import { Button, Dot, phaseName, Segments } from "../ui";
import { Aside, Group, Row, Toggle } from "./parts";
import { change, save } from "./save";

type Bar = Settings["bar"];
type Colored = keyof Bar["colors"];

const ON_BAR: BarField[] = ["action", "say"];
const IN_PANEL: BarField[] = ["step", "target", "tps", "elapsed", "tokens"];

const COLORED: Colored[] = ["working", "asking", "paused", "done", "error"];

const SPOTS = ["top-left", "top", "top-right", "bottom-left", "bottom", "bottom-right"] as const;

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
  return t(`settings.bar.hard.${bad.length === 2 ? "both" : bad[0]}`);
}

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
  const width = widthOf(say ? "wide" : phase === "working" ? "work" : phase === "paused" ? "open" : phase === "done" ? "small" : "wide");
  // Drawn as small as it takes to fit the widest bar, whatever is shown now, so that nothing changes its size but the bar.
  const fit = Math.min(1, room / WIDTH.wide);
  const look = { background: `rgb(var(--bar-rgb) / ${bar.opacity})`, zoom: bar.scale * fit };
  const figures = IN_PANEL.filter((f) => bar.show[f]);
  return (
    <div ref={box} class={`preview ${v} ${h ?? "middle"}`} role="img" aria-label={t("settings.bar.looks", { phase: phaseName(phase) })}
      style={Object.fromEntries(Object.entries(bar.colors).map(([k, c]) => [`--${k}`, c]))}>
      <div class="page">{[70, 92, 84, 40, 88, 76].map((w, i) => <i key={i} style={{ width: `${w}%` }} />)}</div>
      <div class="sample" style={{ ...look, width: `${width}px` }}>
        <div class={`line${brief ? " brief" : ""}`}>
          <Mic size={16} />
          <span class="ask">{t(phase === "asking" ? "bar.box.answer" : phase === "done" ? "bar.box.goOn" : "bar.box.add")}</span>
          <span class="note"><Dot phase={phase} /><span>{phase === "working" && bar.show.action ? t("settings.bar.show.action.sample") : t(`settings.bar.notes.${phase}`)}</span></span>
          {phase !== "done" && <Square size={13} fill="currentColor" />}
          {phase !== "done" && <ChevronDown size={17} />}
        </div>
        {say && <div class="say">{t("settings.bar.show.say.sample")}</div>}
      </div>
      {figures.length > 0 && (
        <div class="sample figures" style={{ ...look, width: `${WIDTH.wide}px` }}>{figures.map((f) => <span key={f}>{t(`settings.bar.show.${f}.sample`)}</span>)}</div>
      )}
    </div>
  );
}

function PositionPicker({ position }: { position: BarPosition }) {
  const custom = position.at === "custom" ? position : null;
  return (
    <div class="place">
      <div class="screen" role="radiogroup" aria-label={t("settings.bar.where")}>
        {SPOTS.map((at) => (
          <label key={at} class={at} data-hint={t(`settings.bar.spots.${at}`)}>
            <input type="radio" name="bar-position" aria-label={t(`settings.bar.spots.${at}`)} checked={position.at === at}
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
      <span class="faint">{t(`settings.bar.spots.${position.at}`)}</span>
      {custom && <Button icon={<RotateCcw size={14} />} onClick={() => void save({ bar: { position: { at: "top" } } })}>{t("settings.bar.backToTop")}</Button>}
    </div>
  );
}

/** Only there if the program is installed. */
function StartupRow() {
  const [state, setState] = useState<Requests["host.startup"][1]>(null);
  useEffect(() => {
    // Again as the user comes back: they may have changed it in Windows.
    const look = () => void request("host.startup", {}).then(setState, () => undefined);
    look();
    window.addEventListener("focus", look);
    return () => window.removeEventListener("focus", look);
  }, []);
  if (!state) return null;
  const title = t("settings.startup.title");
  if (state === "blocked") {
    return (
      <Row title={title} about={t("settings.startup.blocked")}>
        <Button onClick={() => void change(() => request("host.startup", { windows: true }))}>{t("settings.startup.windows")}</Button>
      </Row>
    );
  }
  return (
    <Toggle title={title} about={t("settings.startup.about")} on={state === "on"}
      onChange={(on) => void change(async () => setState(await request("host.startup", { on })))} />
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
      <Group>
        <Row title={t("settings.language.title")}>
          <Segments label={t("settings.language.title")} value={settings.value!.language} onChange={(language) => void save({ language })}
            options={[{ value: "system", text: t("common.system") }, { value: "zh-CN", text: t("settings.language.chinese") }, { value: "en", text: t("settings.language.english") }]} />
        </Row>
        <StartupRow />
      </Group>

      <div class="showing">
        <Preview bar={bar} phase={phase} />
        <div class="showing-foot">
          <span class="faint">{t("settings.bar.preview")}</span>
          <Segments label={t("settings.bar.previewOf")} value={phase} onChange={setPhase} options={COLORED.map((p) => ({ value: p, text: phaseName(p) }))} />
        </div>
      </div>

      {([["onBar", ON_BAR], ["inPanel", IN_PANEL]] as const).map(([where, fields]) => (
        <Group key={where} title={t(`settings.bar.${where}`)}>
          {fields.map((f) => (
            <Toggle key={f} title={t(`settings.bar.show.${f}.title`)} about={t(`settings.bar.show.${f}.about`)} on={saved.show[f]}
              onChange={(on) => void save({ bar: { show: { [f]: on } } })} />
          ))}
        </Group>
      ))}
      <Aside more={<p>{t("settings.bar.alwaysMore")}</p>}>{t("settings.bar.always")}</Aside>

      <Group title={t("settings.bar.look")}>
        <Row title={t("settings.bar.theme.title")} about={t("settings.bar.theme.about")}>
          <Segments label={t("settings.bar.theme.title")} value={saved.theme} onChange={(theme) => void save({ bar: { theme } })}
            options={[{ value: "system", text: t("common.system") }, { value: "light", text: t("settings.bar.theme.light") }, { value: "dark", text: t("settings.bar.theme.dark") }]} />
        </Row>
        {slider("scale", t("settings.bar.scale"), "", 85, 130)}
        {slider("opacity", t("settings.bar.opacity.title"), t("settings.bar.opacity.about"), 80, 100)}
        <Row title={t("settings.bar.position.title")} about={t("settings.bar.position.about")}>
          <PositionPicker position={saved.position} />
        </Row>
      </Group>

      <Group title={t("settings.bar.marks.group")}>
        <Toggle title={t("settings.bar.marks.title")} about={t("settings.bar.marks.about")} on={settings.value!.marks.fade}
          onChange={(fade) => void save({ marks: { fade } })} />
      </Group>

      <Group title={t("settings.bar.colors")}>
        {COLORED.map((p) => {
          const own = bar.colors[p];
          const { [p]: _, ...others } = saved.colors;
          return (
            <Row key={p} title={<span class="state"><Dot phase={p} />{phaseName(p)}</span>}
              about={own && <span class="bad" role="status">{hardToSee(own, saved.theme)}</span>}>
              {saved.colors[p] && <Button look="quiet" label={t("settings.bar.colorDefault", { phase: phaseName(p) })} icon={<RotateCcw size={14} />} onClick={() => commit({ colors: others })}>{t("settings.bar.default")}</Button>}
              <label class="swatch" data-hint={t("settings.bar.pick")}>
                <span style={{ background: own ?? `var(--${p})` }} />
                <input type="color" aria-label={t("settings.bar.colorOf", { phase: phaseName(p) })}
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
        <span class="faint">{t("settings.bar.resetAbout")}</span>
        <Button icon={<RotateCcw size={14} />}
          onClick={() => void change(() => request("settings.reset-bar"), { text: t("settings.bar.resetDone"), undo: { bar: saved } })}>{t("settings.bar.reset")}</Button>
      </div>
    </>
  );
}
