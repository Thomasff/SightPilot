import { useLayoutEffect, useRef } from "preact/hooks";
import { signal } from "@preact/signals";
import { render } from "preact";
import { conversation, onEvent, send, settings } from "../link";
import "../ui";
import "./bar.css";
import { Below } from "./Below";
import { Capsule } from "./Capsule";
import { called, end, enter, escape, held, leave, openBox, panelOpen, shape } from "./state";
import { MOVE_MS, moving, ROOM, WIDTH, widthOf } from "./width";

const side = signal<{ opens: "down" | "up"; maxHeight: number; from: number; to: number }>({ opens: "down", maxHeight: Math.max(screen.availHeight * 0.7, 400), from: 0, to: Infinity });

onEvent((e) => {
  if (e.type === "host.side") side.value = e;
  if (e.type === "host.input") e.toggle ? called() : openBox();
  if (e.type === "panel" && e.panel.do === "expand") panelOpen.value = true;
  if (e.type === "panel" && e.panel.do === "collapse") panelOpen.value = false;
});
window.addEventListener("keydown", (e) => {
  // In the middle of a word Esc belongs to the input method.
  if (e.key === "Escape" && !e.isComposing) escape();
});

function Bar() {
  const root = useRef<HTMLDivElement>(null);
  /** What the window shows of the page: its left end and its right one. */
  const shown = useRef<[number, number] | null>(null);
  const bar = settings.value?.bar;
  const { opens, maxHeight, from, to } = side.value;

  const scale = bar?.scale ?? 1;
  const [first, last] = [from / scale, Math.min(ROOM, to / scale)];   // of the page, on the screen
  const width = Math.min(widthOf(shape.value), last - first);
  // The page has room for all the bar may take and does not move when the bar changes, so the bar finds its own place in
  // it. It opens to the right: what is under the mouse stays there, and it closes to where it was.
  const pixel = 1 / (scale * devicePixelRatio);
  const inside = (left: number, width: number) => Math.round(Math.max(first, Math.min(left, last - width)) / pixel) * pixel;
  const home = inside((ROOM - WIDTH.small) / 2, WIDTH.small);
  const left = inside(held.value === null ? home : held.value - width, width);
  end.at = left + width;
  end.steady = home + widthOf("open") <= last + pixel;
  const middle = (held.value === null ? left : home) + WIDTH.small / 2;

  const tall = () => Math.max(Math.ceil(root.current!.getBoundingClientRect().height), moving.peek());
  const report = (from: number, to: number) => {
    shown.current = [from, to];
    send({
      type: "host.size", left: from, width: to - from, height: tall(),
      widest: ROOM * scale, middle: middle * scale,
    });
  };

  useLayoutEffect(() => {
    if (!root.current) return;
    const [from, to] = [left * scale, (left + width) * scale];
    const before = shown.current;
    if (!before) return report(from, to);
    // The window opens at once for all the bar will take, and closes behind it once it has moved.
    report(Math.min(from, before[0]), Math.max(to, before[1]));
    const timer = setTimeout(() => report(from, to), MOVE_MS + 50);
    return () => clearTimeout(timer);
  }, [bar === undefined, left, width, scale]);

  useLayoutEffect(() => {
    if (!root.current) return;
    let last = 0;
    const watch = new ResizeObserver(() => {
      const height = tall();
      if (last !== (last = height)) report(...shown.current!);
    });
    watch.observe(root.current);
    return () => watch.disconnect();
  }, [bar === undefined, scale]);

  // Like the width: at once for the higher of the two, and closed behind it once it has moved.
  useLayoutEffect(() => {
    if (root.current && shown.current) report(...shown.current);
  }, [moving.value]);

  if (!bar) return null;
  return (
    <div ref={root} class={`bar ${opens}`} data-workspace={conversation.value?.workspace}
      style={{ zoom: scale, left: `${left}px`, width: `${width}px`, "--width": `${width}px`, "--row": held.value === null ? `${width}px` : "0px", maxHeight: `${maxHeight / scale}px`, "--bar-alpha": bar.opacity }}
      onPointerEnter={enter} onPointerLeave={leave}
      onTransitionRun={(e) => {
        const grown = e.target as Element;
        if (e.propertyName === "height" && !grown.matches(".away")) moving.value = Math.ceil(root.current!.getBoundingClientRect().height + grown.scrollHeight * scale);
      }}
      onTransitionEnd={(e) => {
        if (e.propertyName === "height") moving.value = 0;
      }}
      onMouseDown={(e) => {
        // Pressing a button or the bar itself leaves the focus, and with it a pause, where it is.
        const on = e.target as Element;
        if (on.closest("[data-path]") || !on.closest("textarea, .markdown, .diff, .entries")) e.preventDefault();
      }}>
      <Capsule />
      <Below />
    </div>
  );
}

render(<Bar />, document.getElementById("app")!);
