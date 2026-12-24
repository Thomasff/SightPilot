import { ArrowUp, ChevronDown, ChevronUp, Layers, Mic as MicIcon, MicOff, Minus, Square, SquarePen, TriangleAlert } from "lucide-preact";
import { signal } from "@preact/signals";
import { useEffect, useLayoutEffect, useRef, useState } from "preact/hooks";
import { confirms, mic, onEvent, send, settings, status } from "../link";
import type { Mic, Status } from "../protocol";
import { Button, Dot, phaseNames } from "../ui";
import {
  answering, background, beside, box, boxEntered, boxLeft, busiest, clickMic, doing, draft, end, explaining, fold, fresh, gripped, hasDraft, live, ongoing, openBox, opened, over, panelOpen, passing, reach, recognizing,
  near, resume, secondsLeft, setComposing, setDraft, shape, shrink, spoken, submit, talk, talkEnds, talking, typing, unfold,
} from "./state";
import { tour } from "../tour";

/** The state in a word or two. */
export function stateName(s: Status) {
  if (confirms.value.length > 0) return confirms.value[0].draft ? "正在写" : "等你确认";
  if (s.phase === "done") return s.outcome === "stopped" ? "已停止" : s.outcome === "failed" ? "没做成" : "完成";
  return phaseNames[s.phase];
}

const pauseTexts = { touched: "停手后自动继续", changed: "你改了内容，等你继续", unclear: "没听清", typing: "稍后自动继续" };
export function pauseText(pause: Status["pause"]) {
  const why = pause?.why ?? "touched";
  if (why === "away") return `要用一下 ${pause!.app}`;
  return why === "unclear" && secondsLeft.value !== null ? `没听清，${secondsLeft.value}s 后继续` : pauseTexts[why];
}

/** The row that is always there. */
export function Capsule() {
  const s = status.value;
  const small = shape.value === "small";
  const behind = background.value;
  // With words in the box or a pause to explain, the rest makes room.
  const roomy = !typing.value && !hasDraft.value;
  const note = remark(roomy);
  // The box is then only a place to click, and the room goes to what is being done.
  const brief = roomy && !recognizing.value && (s.phase === "working" || s.phase === "paused" || (small && !fresh.value) || behind?.phase === "working");
  // Open, but nobody is typing: it looks as it did when it was small, so that nothing changes under the mouse.
  const resting = roomy && over.value && !behind && !recognizing.value && !passing.value;
  const timer = useRef<number | undefined>(undefined);
  const still = () => {
    clearTimeout(timer.current);
    timer.current = undefined;
  };
  return (
    <div class={`capsule ${shape.value}${brief ? " brief" : resting ? " resting" : ""}${small && cut.value ? " cut" : ""}`} {...drag}
      onPointerOver={(e) => {
        // Not from the microphone where opening moves it away from the mouse that is about to press it.
        if (!small || e.buttons || (!end.steady && (e.target as Element).closest(".mic-spot"))) still();
        else timer.current ??= window.setTimeout(() => (still(), reach()), REST_MS);
      }}
      onPointerLeave={still}>
      <MicButton />
      <Box brief={brief} />
      {(note || behind || !fresh.value) && (
        <span class="note">
          {behind ? <Dot phase={behind.phase} /> : !fresh.value && <Dot phase={s.outcome === "failed" ? "error" : s.outcome === "stopped" ? "paused" : s.phase} />}
          {note && <span class={`main ${behind?.phase ?? s.phase}`}>{note}</span>}
        </span>
      )}
      {/* Always a place to take hold of. A click there is meant for the box. */}
      {!note && <span class="spare" onClick={() => pressed && openBox()} />}
      {!small && (
        <span class="buttons">
          {hasDraft.value && <Button look="primary" icon={<ArrowUp size={16} />} label="发送（回车）" onClick={submit} />}
          {s.phase === "paused" && !typing.value && (
            <Button class="resume" onClick={resume}>{hasDraft.value ? "放弃草稿，继续" : s.pause?.why === "away" ? "现在用" : "继续"}</Button>
          )}
          {beside.value > 0 && !typing.value && (
            <Button look="quiet" class="beside" data-hint={`后台有 ${beside.value} 项，点击查看`} aria-label={`后台有 ${beside.value} 项`} onClick={unfold}>
              <Layers size={14} />{beside.value}
            </Button>
          )}
          {over.value && !behind && ongoing.value && !hasDraft.value && (
            <Button look="quiet" icon={<SquarePen size={15} />} label="新对话" onClick={() => send({ type: "conversation.new" })} />
          )}
          {(!over.value || live.value.length > 0) && <Button look="quiet" class="stop" icon={<Square size={12} fill="currentColor" />} label="停止" onClick={() => send({ type: "stop" })} />}
          <Unfold />
          {over.value && !behind && <Button look="quiet" icon={<Minus size={16} />} label="缩小" onClick={shrink} />}
        </span>
      )}
    </div>
  );
}

const REST_MS = 120, HABIT_MS = 500;

/** Unfolds the panel as soon as the mouse is on it. */
function Unfold() {
  const timer = useRef<number | undefined>(undefined);
  const openedAt = useRef(-HABIT_MS);
  const open = panelOpen.value;
  return (
    <Button look="quiet" icon={open ? <ChevronUp size={17} /> : <ChevronDown size={17} />} class="unfold"
      label={open ? "收起对话" : "展开对话"} data-hint={undefined} aria-expanded={open}
      onPointerEnter={(e) => {
        // Not on the way to somewhere else, and not while something is dragged or the microphone is held.
        if (open || e.buttons) return;
        timer.current = window.setTimeout(() => {
          openedAt.current = performance.now();
          unfold();
        }, REST_MS);
      }}
      onPointerLeave={() => clearTimeout(timer.current)}
      onClick={() => {
        clearTimeout(timer.current);
        if (!open) unfold();
        // Who clicks out of habit, just after it unfolded by itself, wants it open.
        else if (performance.now() - openedAt.current > HABIT_MS) {
          opened.value = over.value;   // the mouse is still on it
          fold();
        }
      }} />
  );
}

// ---------- the middle ----------

const HOLDING = "按住说话 松开结束", LET_GO = "松开结束";

/** What stands beside the box: the action, or why it does not go on, or else the state in a word or two. */
function remark(roomy: boolean) {
  const s = status.value;
  // Where the box is empty it says these itself.
  if (hasDraft.value && talking.value) return LET_GO;
  if (hasDraft.value && recognizing.value) return "正在识别…";
  if (hasDraft.value && passing.value && spoken.value) return passing.value;
  if (confirms.value.length > 0 && s.held) return `先选一个，再按“${s.held}”做`;
  if (!roomy) return undefined;
  if (background.value) return passing.value ?? background.value.text;
  if (fresh.value) return undefined;
  // What was heard before that is over; what is being said now is not.
  if (s.phase === "paused" && s.pause?.why === "unclear" && !mic.value.draft) return pauseText(s.pause);
  if (s.phase === "paused") return passing.value ?? (s.pause?.why === "changed" ? "你改了内容" : pauseText(s.pause));
  if (s.phase === "working") return passing.value ?? (s.waiting && busiest.value ? doing(busiest.value) : undefined) ?? ((settings.value!.bar.show.action && s.action) || s.step?.title || s.task || stateName(s));
  return stateName(s);
}

function placeholder(s: Status, brief: boolean) {
  if (talking.value) return shape.value === "small" || shape.value === "work" ? LET_GO : HOLDING;
  if (recognizing.value) return "正在识别…";
  // What the assistant remarks on belongs beside the box; what the microphone says belongs in it.
  if (passing.value && spoken.value && !brief) return passing.value;
  if (answering.value) return "打字回答";
  if (s.phase === "asking" && confirms.value.length === 0) return s.question?.options ? "点选项，或打字回答" : "打字回答";
  if (!over.value) return typing.value ? "补充或改正" : "插话";
  const { state, by } = mic.value;
  if (by && !typing.value) return `${named(by)}在用`;
  if (!fresh.value) return "接着说";
  const listens = state === "listening" || state === "hearing";
  if (!typing.value) return listens ? "正在听" : "说点什么";
  if (listens) return "直接说，或写在这里";
  return ongoing.value ? "接着上次的对话说" : "想让我做什么？";
}

const HOLD_MS = 350, STILL = 6;   // CSS pixels: further is selecting text

function Box({ brief }: { brief: boolean }) {
  const press = useRef<{ x: number; y: number; timer: number } | null>(null);
  const wanted = typing.value;
  useEffect(() => {
    if (wanted) box.current!.focus();   // the caret is still where it was
  }, [wanted]);
  const letGo = () => {
    near(false);
    clearTimeout(press.current?.timer);
    press.current = null;
  };
  return (
    <span class="spot">
      <textarea ref={box} class="box" rows={1} aria-label="对 SightPilot 说，按住可以说话" placeholder={placeholder(status.value, brief)} value={draft.value}
        onInput={(e) => setDraft(e.currentTarget.value)}
        onPointerDown={(e) => {
          if (e.button !== 0) return;
          // Pressed while the window is not active, the page may never hear of a focus.
          openBox();
          e.currentTarget.setPointerCapture(e.pointerId);
          letGo();
          const hold = () => {
            // A hand that is not quite still selects a letter, which must not be replaced.
            const { selectionEnd } = box.current!;
            box.current!.setSelectionRange(selectionEnd, selectionEnd);
            talk(true);
          };
          near(true);
          press.current = { x: e.clientX, y: e.clientY, timer: window.setTimeout(hold, HOLD_MS) };
        }}
        onPointerMove={(e) => {
          const p = press.current;
          if (p && Math.hypot(e.clientX - p.x, e.clientY - p.y) > STILL) letGo();
        }}
        onLostPointerCapture={() => (letGo(), talkEnds())}
        onFocus={(e) => boxEntered() || e.currentTarget.blur()} onBlur={boxLeft}
        onCompositionStart={() => setComposing(true)} onCompositionEnd={() => setComposing(false)}
        onKeyDown={(e) => {
          // 229: the Enter that ends a composition, which some input methods send after the composition is over.
          if (e.key !== "Enter" || e.shiftKey || e.isComposing || e.keyCode === 229) return;
          e.preventDefault();
          submit();
        }} />
      {shape.value === "small" && hasDraft.value && <Beginning />}
    </span>
  );
}

/** The draft goes on beyond what the small bar shows. */
const cut = signal(false);

/** How the draft begins, over the box of the small bar: a textarea cannot end in dots. */
function Beginning() {
  const el = useRef<HTMLSpanElement>(null);
  useLayoutEffect(() => {
    const watch = new ResizeObserver(() => (cut.value = el.current!.scrollWidth > el.current!.clientWidth));
    watch.observe(el.current!);
    return () => {
      watch.disconnect();
      cut.value = false;
    };
  }, [draft.value]);
  return <span ref={el} class="beginning" aria-hidden="true">{draft.value.trim().replace(/\s+/g, " ")}</span>;
}

// ---------- microphone ----------

const micNames: Record<Mic["state"], string> = {
  off: "点击打开一直听，按住说话", failed: "麦克风出错，已停止听。点击重试", automuted: "正在打字，先不听。点击离开输入框，接着听",
  listening: "正在听，点击关掉", hearing: "正在听，点击关掉", talking: "松开结束", recognizing: "正在识别",
};
/** A name in Latin letters stands apart from the words after it. */
const named = (app: string) => (/[a-z0-9]$/i.test(app) ? app + " " : app);

/** Held, it takes what is said into the box. A click has it always listen, or no more. */
function MicButton() {
  const { state, by } = mic.value;
  const name = by ? `${named(by)}正在用麦克风，先不听。点一下照样听` : micNames[state];
  const timer = useRef<number | undefined>(undefined);
  const talked = useRef(false);
  return (
    <span class="mic-spot">
      <Glow />
      <Button look="quiet" class={`mic ${state} ${tour.value === "listen" ? "here" : ""}`} label={name} data-hint={state === "talking" || explaining.value ? undefined : name}
        icon={state === "failed" ? <TriangleAlert size={16} /> : state === "off" || state === "automuted" ? <MicOff size={16} /> : <><Flow on={state === "hearing"} /><MicIcon size={16} /></>}
        onPointerDown={(e) => {
          if (e.button !== 0) return;
          e.currentTarget.setPointerCapture(e.pointerId);
          talked.current = false;
          gripped.value = shape.peek();
          near(true, true);
          timer.current = window.setTimeout(() => (talked.current = true, talk(true)), HOLD_MS);
        }}
        onLostPointerCapture={() => (near(false), clearTimeout(timer.current), talkEnds(), gripped.value = null)}
        onClick={() => talked.current || clickMic()} />
    </span>
  );
}

/** Colours that come over the microphone while it hears someone, and go again. They are not there otherwise, so nothing turns unseen. */
function Flow({ on }: { on: boolean }) {
  const [there, setThere] = useState(false);
  useLayoutEffect(() => {
    if (on) setThere(true);
  }, [on]);
  if (!on && !there) return null;
  return <span class={on ? "flow on" : "flow"} onTransitionEnd={() => on || setThere(false)}><i /><i /><i /></span>;
}

/** Light that spreads from the microphone while the user talks, by how loud it is. */
function Glow() {
  const el = useRef<HTMLSpanElement>(null);
  const level = useRef(0);
  const on = talking.value;
  useEffect(() => {
    if (!on) return;
    level.current = 0;
    return onEvent((e) => {
      if (e.type !== "mic.level") return;
      // Up at once and down slowly, or it would flicker with every syllable.
      level.current = Math.max(e.level, level.current * 0.85);
      // By way of a style, so that ten times a second nothing has to be drawn anew by the page.
      el.current!.parentElement!.style.setProperty("--level", level.current.toFixed(3));
    });
  }, [on]);
  if (!on) return null;
  return (
    // How far a ring goes is settled as it sets out. Changed on its way, it would jump, and shrink when the voice drops.
    <span ref={el} class="glow" aria-hidden="true"
      onAnimationIteration={(e) => (e.target as HTMLElement).style.setProperty("--reach", level.current.toFixed(3))}>
      <i /><i /><i />
    </span>
  );
}

// ---------- dragging ----------

// The shell moves the window once told, so all that is needed here is the start.
let pressed: { x: number; y: number } | null = null;
const drag = {
  onPointerDown(e: PointerEvent) {
    const blank = !(e.target as Element).closest("button, textarea");
    pressed = blank && e.button === 0 ? { x: e.clientX, y: e.clientY } : null;
  },
  onPointerMove(e: PointerEvent) {
    if (!pressed || e.buttons !== 1 || Math.hypot(e.clientX - pressed.x, e.clientY - pressed.y) < 5) return;
    pressed = null;
    send({ type: "host.drag" });
  },
};
