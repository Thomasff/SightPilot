import type { ComponentChildren } from "preact";
import { useState } from "preact/hooks";
import { Fold, Switch } from "../ui";

export function Group({ title, children }: { title?: string; children: ComponentChildren }) {
  return (
    <section class="group">
      {title && <h3>{title}</h3>}
      <div class="rows">{children}</div>
    </section>
  );
}

export function Row(p: { title: ComponentChildren; about?: ComponentChildren; children?: ComponentChildren }) {
  return (
    <div class="row">
      <div class="what">{p.title}{p.about && <small>{p.about}</small>}</div>
      {p.children}
    </div>
  );
}

/** A remark: what most need, and `more` for those who ask. */
export function Aside({ children, more }: { children: ComponentChildren; more: ComponentChildren }) {
  const [open, setOpen] = useState(false);
  return (
    <div class="aside">
      <p>{children}<button type="button" class="tell" aria-expanded={open} onClick={() => setOpen(!open)}>{open ? "收起" : "了解更多"}</button></p>
      <Fold open={open}>{more}</Fold>
    </div>
  );
}

/** A text of which one line is shown until it is clicked. */
export function Brief({ text }: { text: string }) {
  const [open, setOpen] = useState(false);
  return <button type="button" class="brief" aria-expanded={open} onClick={() => setOpen(!open)}>{text}</button>;
}

/** A row that is one switch: a click anywhere on it counts. */
export function Toggle(p: { title: string; about?: string; on: boolean; onChange: (on: boolean) => void }) {
  return (
    <label class="row">
      <div class="what">{p.title}{p.about && <small>{p.about}</small>}</div>
      <Switch on={p.on} label={p.about ? `${p.title}。${p.about}` : p.title} onChange={p.onChange} />
    </label>
  );
}
