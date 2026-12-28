import { BookOpen, ChevronRight, FolderCheck, MousePointerClick, ScrollText } from "lucide-preact";
import { useEffect, useLayoutEffect, useRef, useState } from "preact/hooks";
import { answering, draft, hasDraft } from "../bar/state";
import { MOVE_MS, moving } from "../bar/width";
import { confirms, decided, send } from "../link";
import type { Confirm } from "../protocol";
import { t } from "../text";
import { Button, Diff, Fold, Markdown } from "../ui";
import { useArmed } from "../ui/armed";
import "./confirm.css";

const ICONS = { action: MousePointerClick, memory: BookOpen, rule: ScrollText, trust: FolderCheck };

let lastGone = -Infinity;

/** What the core compares, see PyText.WordsOnly. */
const wordsOnly = (text: string) => text.replace(/[^\p{L}\p{N}_]/gu, "");

/** The questions only the user may answer, unfolded below the bar one after another. The frame stays: only what is in it
 *  changes, and it goes to the height of the next one in one move. */
export function Confirms() {
  const c = confirms.value[0]!;
  const frame = useRef<HTMLElement>(null);
  const first = useRef(c.id);
  const was = useRef({ id: c.id, height: 0 });
  const move = useRef<Animation | null>(null);

  useLayoutEffect(() => {
    const el = frame.current!, id = was.current.id, running = move.current?.playState === "running";
    if (id === c.id) {
      if (!running) was.current.height = el.offsetHeight;
      return;
    }
    const before = running ? el.offsetHeight : was.current.height;
    move.current?.cancel();
    const height = el.offsetHeight;
    was.current = { id: c.id, height };
    if (height === before || matchMedia("(prefers-reduced-motion: reduce)").matches) return void (moving.value = 0);
    const scale = el.getBoundingClientRect().height / height;
    moving.value = Math.ceil(el.closest(".bar")!.getBoundingClientRect().height + Math.max(0, before - height) * scale);
    const now = move.current = el.animate([{ height: `${before}px` }, { height: `${height}px` }], { duration: MOVE_MS, easing: "cubic-bezier(0.2, 0, 0, 1)" });
    now.onfinish = () => void (moving.value = 0);
  });
  useEffect(() => {
    // It also grows and shrinks by itself, as its code unfolds.
    const watch = new ResizeObserver(() => {
      if (move.current?.playState !== "running") was.current.height = frame.current!.offsetHeight;
    });
    watch.observe(frame.current!);
    return () => {
      watch.disconnect();
      moving.value = 0;
    };
  }, []);

  return (
    <section class="confirm" ref={frame}>
      <Card key={c.id} confirm={c} nth={decided.value + 1} of={decided.value + confirms.value.length} turned={c.id !== first.current} />
    </section>
  );
}

function Card({ confirm: c, nth, of, turned }: { confirm: Confirm; nth: number; of: number; turned: boolean }) {
  const { armed, by } = useArmed(!c.draft);   // counted from when it is all there
  const [next, setNext] = useState(false);
  const [sent, setSent] = useState(false);
  const [open, setOpen] = useState(false);
  const answered = useRef(false);
  const more = useRef<HTMLDivElement>(null);
  const reading = useRef(false);   // the user scrolled up in what is being written
  const early = useRef(false);   // what is in the box was begun before this could be answered: it is no answer
  if (!armed) early.current = hasDraft.value;
  else if (!hasDraft.value) early.current = false;
  const words = armed && !sent && !early.current && !answering.value ? wordsOnly(draft.value) : "";
  const meant = [c.yes, c.also, c.no].find((x) => x && wordsOnly(x) === words);   // what Enter in the box would press

  useEffect(() => {
    setNext(performance.now() - lastGone < 1500);
    return () => void (lastGone = performance.now());
  }, []);

  useLayoutEffect(() => {
    if (c.draft && !reading.current && more.current) more.current.scrollTop = more.current.scrollHeight;
  }, [c.draft, c.detail]);

  const answer = (yes: boolean, also?: true) => ({
    ...by(() => {
      if (answered.current) return;
      answered.current = true;
      setSent(true);
      send({ type: "confirm", id: c.id, yes, ...(also && { also }) });
    }),
    "aria-disabled": !armed || sent,
    "aria-describedby": "confirm-how",
  });

  const Icon = ICONS[c.kind];
  const all = (c.detail || c.diff) && (
    <div class="more" ref={more} onScroll={(e) => {
      const { scrollHeight, scrollTop, clientHeight } = e.currentTarget;
      reading.current = scrollHeight - scrollTop - clientHeight > 24;
    }}>
      {c.detail && <Markdown text={c.detail} />}
      {c.diff && <Diff lines={c.diff} />}
    </div>
  );
  return (
    <div class={`ask ${c.kind} ${armed && !sent ? "armed" : ""} ${turned ? "turned" : ""}`} role="group" aria-labelledby="confirm-title" aria-describedby={c.why ? "confirm-object confirm-why" : "confirm-object"}>
      <header>
        <div class="kind"><Icon size={14} aria-hidden="true" />{t(`confirm.kinds.${c.kind}`)}{of > 1 ? <span class="count" role="img" aria-label={t("confirm.count", { nth, of })}>{nth}/{of}</span> : next && <span class="tag accent">{t("confirm.next")}</span>}
          {c.setting && <button type="button" class="toward" onClick={() => send({ type: "host.manager", page: { tab: "settings", section: "permissions", at: c.setting } })}>{t("confirm.permissions")}</button>}
        </div>
        <h2 id="confirm-title">{c.title}</h2>
        <p id="confirm-object" class={c.why && "told"}>{c.object}</p>
        {c.why && <p id="confirm-why" class="why">{t("confirm.why", { why: c.why })}</p>}
        {c.why && all && (
          <button type="button" class="fold" aria-expanded={open} onClick={() => setOpen(!open)}>
            {t("confirm.code")}<ChevronRight size={14} class="turn" aria-hidden="true" />
          </button>
        )}
      </header>
      {c.why ? <Fold open={open}>{all}</Fold> : all}
      <footer class={c.also && "three"}>
        <span id="confirm-how" role="status">{c.draft ? t("confirm.writing") : armed && (sent ? t("confirm.answered") : meant ? t("confirm.enter", { button: meant }) : t("confirm.how"))}</span>
        <Button class={meant === c.yes ? "meant" : ""} {...answer(true)}>{c.yes}</Button>
        {c.also && <Button class={meant === c.also ? "meant" : ""} {...answer(true, true)}>{c.also}</Button>}
        <Button class={meant === c.no ? "meant" : ""} {...answer(false)}>{c.no}</Button>
      </footer>
    </div>
  );
}
