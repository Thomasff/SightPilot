import { ChevronRight } from "lucide-preact";
import type { ComponentChildren } from "preact";
import { useEffect, useRef } from "preact/hooks";
import { Button } from "../ui";

/** One line of a list that opens to show more. */
export function Row(p: {
  open: boolean; onToggle: () => void; title: string; sub?: ComponentChildren; tags?: ComponentChildren;
  /** Beside the line, not part of what is clicked to open it. */
  side?: ComponentChildren; dim?: boolean; id?: string; children: ComponentChildren;
}) {
  const row = useRef<HTMLLIElement>(null);
  useEffect(() => {
    if (p.open) row.current!.scrollIntoView({ block: "nearest" });
  }, [p.open]);
  return (
    <li ref={row} class={`m-row${p.open ? " open" : ""}${p.dim ? " dim" : ""}`}>
      <div class="m-head">
        <button type="button" class="m-line" aria-expanded={p.open} data-row={p.id} onClick={p.onToggle}>
          <ChevronRight size={14} class="m-chevron" aria-hidden="true" />
          <span class="m-words">
            <span class="m-title">{p.title}</span>
            {p.sub && <span class="m-sub">{p.sub}</span>}
          </span>
          {p.tags && <span class="m-tags">{p.tags}</span>}
        </button>
        {p.side}
      </div>
      {p.open && <div class="m-more">{p.children}</div>}
    </li>
  );
}

export function Section(p: { title: string; about?: string; action?: ComponentChildren; children: ComponentChildren }) {
  return (
    <section>
      <header>
        <h2>{p.title}</h2>
        {p.about && <span class="m-about">{p.about}</span>}
        <span class="m-grow" />
        {p.action}
      </header>
      {p.children}
    </section>
  );
}

/** Asks once more, in place of the buttons that led here. The harmless answer has the focus. */
export function Sure(p: { text: string; yes: string; no: string; onYes: () => void; onNo: () => void }) {
  const no = useRef<HTMLDivElement>(null);
  useEffect(() => no.current?.querySelector<HTMLElement>(".no")?.focus(), []);
  return (
    <div class="m-sure" role="group" aria-label={p.text} ref={no}>
      <span>{p.text}</span>
      <Button look="danger" onClick={p.onYes}>{p.yes}</Button>
      <Button class="no" onClick={p.onNo}>{p.no}</Button>
    </div>
  );
}

export function Empty({ children }: { children: ComponentChildren }) {
  return <p class="m-empty">{children}</p>;
}

/** A name inside a Chinese sentence: spaces go around Latin letters only. */
export const spaced = (name: string) => (/^[\x20-\x7e]+$/.test(name) ? ` ${name} ` : name);

/** Puts the focus on a row, or on the page's title, after what had it is gone. */
export function refocus(id?: string) {
  requestAnimationFrame(() => {
    const row = id && document.querySelector<HTMLElement>(`.memory [data-row="${CSS.escape(id)}"]`);
    (row || document.querySelector<HTMLElement>(".memory h1"))?.focus();
  });
}

export const onSave = (save: () => void) => (e: KeyboardEvent) => {
  if (e.key === "Enter" && e.ctrlKey && !e.isComposing) {
    e.preventDefault();
    save();
  }
};
