import { Check, ChevronRight, CircleHelp, FileCheck, ListChecks, MapPin, Mic, ShieldCheck, ShieldX, Trash2, X } from "lucide-preact";
import { useLayoutEffect, useMemo, useRef, useState } from "preact/hooks";
import type { Item } from "../protocol";
import { t } from "../text";
import { date } from "../text/format";
import { Button, Dot, Fold, Markdown } from "../ui";
import { Changes } from "./Changes";
import "./entries.css";

type Step = Extract<Item, { kind: "step" }>;
type Single = Exclude<Item, Step>;

/** A conversation's entries, oldest first, consecutive steps folded. Used by the bar's panel and the history page.
 * `doing` is the action under way, if the conversation is being worked on; `conversation` its id, where files can be put back. */
export function Entries({ items, conversation, onDelete, doing }: { items: Item[]; conversation?: string; onDelete?: (id: string) => void; doing?: string }) {
  const groups = useMemo(() => {
    const all: (Single | Step[])[] = [];
    for (const item of items) {
      const last = all.at(-1);
      if (item.kind !== "step") all.push(item);
      else if (Array.isArray(last)) last.push(item);
      else all.push([item]);
    }
    return all;
  }, [items]);
  return (
    <ul class="entries">
      {groups.map((g) => Array.isArray(g)
        ? <Steps key={g[0].id} steps={g} onDelete={onDelete} />
        : (
          <li key={g.id} class={`entry ${g.kind}`} data-hint={when(g.at)}>
            <One item={g} conversation={conversation} />
            {onDelete && <Delete label={t("history.deleteEntry")} onDelete={() => onDelete(g.id)} />}
          </li>
        ))}
      {doing && <li class="entry doing"><Dot phase="working" /><span>{doing}</span></li>}
    </ul>
  );
}

const when = (at: number) => date(new Date(at), { dateStyle: "medium", timeStyle: "short" });

function One({ item, conversation }: { item: Single; conversation?: string }) {
  switch (item.kind) {
    case "user":
      return <p class="said">{item.voice && <Mic size={13} aria-label={t("history.voice")} />}{item.text}</p>;
    case "reply":
      return (
        <div class="body">
          <Markdown text={item.text} />
          {item.marked && <span class="aside"><MapPin size={12} aria-hidden="true" />{t("history.marked")}</span>}
        </div>
      );
    case "question":
      return (
        <>
          <CircleHelp class="sign asking" size={15} aria-label={t("history.question")} />
          <div class="body">
            <Markdown text={item.text} />
            {item.options && <p class="tags">{item.options.map((o) => <span key={o} class="tag">{o}</span>)}</p>}
          </div>
        </>
      );
    case "confirm":
      return (
        <>
          {item.yes ? <ShieldCheck class="sign yes" size={15} aria-hidden="true" /> : <ShieldX class="sign" size={15} aria-hidden="true" />}
          <p class="body">{t(item.yes ? "history.allowed" : "history.declined", { what: item.text })}</p>
        </>
      );
    case "notice":
      return <p class="body">{item.text}</p>;
    case "result":
      return (
        <>
          <FileCheck class="sign yes" size={15} aria-hidden="true" />
          <div class="body">
            {item.text && <Markdown text={item.text} />}
            {conversation && item.files && <Changes conversation={conversation} files={item.files} />}
          </div>
        </>
      );
  }
}

function Steps({ steps, onDelete }: { steps: Step[]; onDelete?: (id: string) => void }) {
  const [open, setOpen] = useState(false);
  const failed = steps.filter((s) => !s.ok).length;
  return (
    <li class="entry steps">
      <div class="body">
        <button type="button" class="fold" aria-expanded={open} data-hint={when(steps[0].at)} onClick={() => setOpen(!open)}>
          <ListChecks size={15} aria-hidden="true" />
          {t("history.steps", { count: steps.length })}{failed > 0 && <span class="failed">{t("history.stepsFailed", { count: failed })}</span>}
          <ChevronRight size={14} class="turn" aria-hidden="true" />
        </button>
        <Fold open={open}>
          <ol>
            {steps.map((s, i) => (
              <li key={s.id} class={s.ok ? undefined : "failed"} data-hint={when(s.at)}>
                {s.ok ? <Check size={13} aria-hidden="true" /> : <X size={13} aria-label={t("history.failedStep")} />}
                <span class="what">{s.text}</span>
                {/* Named once, until it changes. */}
                {s.app && s.app !== steps[i - 1]?.app && <span class="app">{s.app}</span>}
                {onDelete && <Delete label={t("history.deleteStep")} onDelete={() => onDelete(s.id)} />}
              </li>
            ))}
          </ol>
        </Fold>
      </div>
      {onDelete && !open && (
        <Delete label={steps.length > 1 ? t("history.deleteSteps", { count: steps.length }) : t("history.deleteStep")} onDelete={() => steps.forEach((s) => onDelete(s.id))} />
      )}
    </li>
  );
}

/** Asks once more in place; looking away calls it off. */
function Delete({ label, onDelete }: { label: string; onDelete: () => void }) {
  const [sure, setSure] = useState(false);
  const off = () => setSure(false);
  if (sure) {
    return (
      <Button look="danger" class="delete sure" ref={(b: HTMLButtonElement | null) => b?.focus()} onClick={() => { off(); onDelete(); }}
        onBlur={off} onMouseLeave={off} onKeyDown={(e: KeyboardEvent) => e.key === "Escape" && off()}>{t("history.sure")}</Button>
    );
  }
  return (
    <Button look="quiet" class="delete hidden" icon={<Trash2 size={14} />} label={label} onClick={() => setSure(true)} />
  );
}

/** Entries in a scrolling area. With `follow` it stays at the end as they arrive, unless the user scrolled up. */
export function Log({ follow, ...rest }: { items: Item[]; conversation?: string; onDelete?: (id: string) => void; doing?: string; follow?: boolean }) {
  const el = useRef<HTMLDivElement>(null);
  const atEnd = useRef(true);
  useLayoutEffect(() => {
    if (follow && atEnd.current) el.current!.scrollTop = el.current!.scrollHeight;
  }, [rest.items, rest.doing, follow]);
  // A question that unfolds beside it takes some of its height.
  useLayoutEffect(() => {
    if (!follow) return;
    const watch = new ResizeObserver(() => {
      if (atEnd.current) el.current!.scrollTop = el.current!.scrollHeight;
    });
    watch.observe(el.current!);
    return () => watch.disconnect();
  }, [follow]);
  return (
    <div class="log" ref={el} tabIndex={0} onScroll={() => {
      const { scrollHeight, scrollTop, clientHeight } = el.current!;
      atEnd.current = scrollHeight - scrollTop - clientHeight < 24;
    }}>
      <Entries {...rest} />
    </div>
  );
}
