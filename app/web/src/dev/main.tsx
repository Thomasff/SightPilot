import { signal } from "@preact/signals";
import { render } from "preact";
import { onEvent, request, send, settings, status } from "../link";
import type { BarPosition, Event, Mark } from "../protocol";
import { Button } from "../ui";
import "./dev.css";
import { manager, round, scene, scenes, show } from "./scenes";

// A pretend desktop for working on the pages in a browser: the bar sits where the shell would put it, marks are
// drawn roughly, and any script can be played. Not part of the product.

const scripts = signal<{ name: string; title: string; about: string }[]>([]);
const size = signal({ left: 0, width: 420, height: 48, widest: 420 });
const marks = signal<Mark[]>([]);
const toast = signal<{ title: string; text: string } | null>(null);

let touring = false;

void request("dev.list", {}).then((list) => (scripts.value = list));
onEvent((e) => {
  if (e.type === "mark") marks.value = [...marks.value.filter((m) => m.id !== e.mark.id), e.mark];
  if (e.type === "mark.clear") marks.value = e.id ? marks.value.filter((m) => m.id !== e.id) : [];
  if (e.type === "toast") {
    toast.value = e;
    setTimeout(() => (toast.value = null), 5000);
  }
  if (e.type === "settings" && touring !== (e.settings.tour !== "off")) {
    touring = !touring;
    manager.value = touring ? manager.value ?? { tab: "history" } : null;
  }
  if (e.type === "panel" && e.panel.do === "open") manager.value = e.panel.page ?? { tab: "history" };
});
// The bar and manager frames tell this page what they would tell the shell.
window.addEventListener("message", (e) => {
  if (e.origin !== location.origin) return;
  if (e.data?.type === "host.size") size.value = e.data;
  if (e.data?.type === "host.manager") manager.value = e.data.page;
  if (e.data?.type === "host.close") manager.value = null;
  if (e.data?.type === "host.bar") toBar({ type: "host.input" });
});

const toBar = (e: Event) => document.querySelector<HTMLIFrameElement>("#bar")!.contentWindow!.postMessage(e, location.origin);

/** The keys the shell watches for: Ctrl pressed twice, and the right one held. */
let tapped = 0, talking = 0;
let alone = false;   // no other key came with it
function keys(at: Window) {
  at.addEventListener("keydown", (e) => {
    alone = e.key === "Control" && (alone || !e.repeat);
    if (e.code !== "ControlRight" || e.repeat) return;
    clearTimeout(talking);
    talking = window.setTimeout(() => {
      talking = -1;
      toBar({ type: "host.talk", on: true });
    }, 300);
  });
  at.addEventListener("keyup", (e) => {
    if (e.key !== "Control") return;
    clearTimeout(talking);
    if (talking === -1) {
      toBar({ type: "host.talk", on: false });
      alone = false;
    }
    talking = 0;
    if (!alone) return void (tapped = 0);
    const now = performance.now(), twice = now - tapped < 400;
    tapped = twice ? 0 : now;
    if (twice) toBar({ type: "host.input", toggle: true });
  });
}
keys(window);

/** The whole page is there, and only what the window would show of it can be seen and clicked. */
function framed({ left, width, height, widest }: typeof size.value) {
  return { width: `${widest}px`, height: `${height}px`, clipPath: `inset(0 ${widest - left - width}px 0 ${left}px)` };
}

function place(at: BarPosition) {
  if (at.at === "custom") return { left: `${at.x * 100}%`, top: `${at.y * 100}%`, transform: "translateX(-50%)" };
  const [v, h] = at.at.split("-");
  return {
    [v]: "0px",
    ...(h ? { [h]: "0px" } : { left: "50%", transform: "translateX(-50%)" }),
  };
}

function Dev() {
  return (
    <div class="dev">
      <aside>
        {scenes.map((g) => (
          <>
            <b>{g.title}</b>
            {g.scenes.map((s) => (
              <button key={s.title} type="button" class={s === scene.value ? "now" : ""} onClick={() => void show(s, toBar)}>{s.title}</button>
            ))}
          </>
        ))}
        <b>剧本</b>
        {scripts.value.map((s) => (
          <button key={s.name} type="button" title={s.about} onClick={() => send({ type: "dev.play", name: s.name })}>{s.title}</button>
        ))}
        <hr />
        {/* The bar keeps the focus, as with a key. */}
        <Button onMouseDown={(e) => e.preventDefault()} onClick={() => toBar({ type: "host.input", toggle: true })}>按快捷键</Button>
        <Button onPointerDown={() => toBar({ type: "host.talk", on: true })} onPointerUp={() => toBar({ type: "host.talk", on: false })}>按住说话的键</Button>
        <Button onClick={() => (manager.value = manager.value ? null : { tab: "history" })}>管理窗口</Button>
        <code>{status.value.phase}</code>
      </aside>
      <div class="desktop" onPointerDown={() => toBar({ type: "host.outside" })}>
        <div class="sheet" />
        {scene.value?.about && <p class="about">{scene.value.about}</p>}
        {marks.value.map((m) => (
          <div key={m.id} class="mark" style={{ color: m.color, background: m.background }}>{m.text ?? m.shape ?? "标注"}</div>
        ))}
        {manager.value && <iframe id="manager" key={`manager ${round.value}`} src={`manager.html#${manager.value.tab}`} title="管理窗口" onLoad={(e) => {
          const page = e.currentTarget.contentWindow!;
          keys(page);
          if (manager.value) page.postMessage({ type: "host.page", page: manager.value } satisfies Event, location.origin);
        }} />}
        <iframe id="bar" key={`bar ${round.value}`} src="bar.html" title="状态条" onLoad={(e) => keys(e.currentTarget.contentWindow!)}
          style={{ ...framed(size.value), ...place(settings.value?.bar.position ?? { at: "top" }) }} />
        {toast.value && <div class="toast"><b>{toast.value.title}</b><br />{toast.value.text}</div>}
      </div>
    </div>
  );
}

render(<Dev />, document.getElementById("app")!);
