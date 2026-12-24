import type { ComponentChildren } from "preact";
import { Switch } from "../ui";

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

/** A row that is one switch: a click anywhere on it counts. */
export function Toggle(p: { title: string; about?: string; on: boolean; onChange: (on: boolean) => void }) {
  return (
    <label class="row">
      <div class="what">{p.title}{p.about && <small>{p.about}</small>}</div>
      <Switch on={p.on} label={p.about ? `${p.title}。${p.about}` : p.title} onChange={p.onChange} />
    </label>
  );
}
