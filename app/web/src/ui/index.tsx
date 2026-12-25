import { effect, signal } from "@preact/signals";
import MarkdownIt from "markdown-it";
import type { ComponentChildren, JSX } from "preact";
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import { settings } from "../link";
import { t } from "../text";
import { fileLinks } from "./files";
import "./hint";
import type { DiffLine, Phase } from "../protocol";
import "./tokens.css";
import "./ui.css";

// The pieces every page is built from. Looks are in ui.css, values in tokens.css.

type ButtonProps = Omit<JSX.IntrinsicElements["button"], "icon"> & {
  look?: "primary" | "danger" | "quiet";
  /** An icon alone: `label` is then what it is called. */
  icon?: ComponentChildren;
  label?: string;
};

export function Button({ look = undefined, icon, label, children, class: more, ...rest }: ButtonProps) {
  const alone = icon !== undefined && children === undefined;
  return (
    <button type="button" class={["button", look, alone && "icon", more].filter(Boolean).join(" ")}
      data-hint={label} aria-label={label} {...rest}>
      {icon}
      {children}
    </button>
  );
}

export function Switch(p: { on: boolean; label: string; disabled?: boolean; onChange: (on: boolean) => void }) {
  return (
    <input type="checkbox" role="switch" class="switch" checked={p.on} disabled={p.disabled} aria-label={p.label}
      onChange={(e) => p.onChange(e.currentTarget.checked)} />
  );
}

export function Segments<T extends string>(p: {
  value: T; label: string; options: { value: T; text: string }[]; onChange: (value: T) => void;
}) {
  // One stop for Tab; the arrows move and choose, as with any radio group.
  const step = (e: KeyboardEvent) => {
    const by = { ArrowRight: 1, ArrowDown: 1, ArrowLeft: -1, ArrowUp: -1 }[e.key];
    if (!by) return;
    e.preventDefault();
    const at = (p.options.findIndex((o) => o.value === p.value) + by + p.options.length) % p.options.length;
    ((e.currentTarget as HTMLElement).children[at] as HTMLElement).focus();
    p.onChange(p.options[at].value);
  };
  return (
    <div class="segments" role="radiogroup" aria-label={p.label} onKeyDown={step}>
      {p.options.map((o) => (
        <button type="button" role="radio" key={o.value} aria-checked={o.value === p.value} tabIndex={o.value === p.value ? 0 : -1}
          onClick={() => p.onChange(o.value)}>
          {o.text}
        </button>
      ))}
    </div>
  );
}

export function Dot({ phase }: { phase: Phase }) {
  return <span class={`dot ${phase}`} aria-hidden="true" />;
}

/** @param at 0 to 1. `still`: it does not go on now. */
export function Progress({ at, still }: { at: number; still?: boolean }) {
  return (
    <div class={`progress${still ? " still" : ""}`} role="progressbar" aria-valuemin={0} aria-valuemax={100} aria-valuenow={Math.floor(at * 100)}>
      <i style={{ width: `${at * 100}%` }} />
    </div>
  );
}

/** Unfolds what it holds, and folds it away again; what is open from the start just stands there. `onStep` goes with
 * every frame of it, to keep it in view. */
export function Fold({ open, onStep, children }: { open: boolean; onStep?: () => void; children: ComponentChildren }) {
  const box = useRef<HTMLDivElement>(null);
  const [there, setThere] = useState(open);
  const still = useRef(open);
  const held = useRef(children);   // still shown while it folds away
  if (open) held.current = children;
  useLayoutEffect(() => {
    const el = box.current;
    if (!el) return;
    if (open) setThere(true);
    else still.current = false;
    let frame = 0;
    const step = () => {
      if (open) onStep?.();
      if (el.getAnimations().length > 0) frame = requestAnimationFrame(step);
      else if (!open) setThere(false);
    };
    step();
    return () => cancelAnimationFrame(frame);
  }, [open]);
  if (!open && !there) return null;
  return <div ref={box} class={`unfolds${open ? "" : " away"}${still.current ? " still" : ""}`} inert={!open}>{held.current}</div>;
}

/** The ball of light of the first pages, where a page has nothing else to show. */
export function Marble({ size }: { size: number }) {
  return <div class="marble" style={{ "--size": `${size}px` }} aria-hidden="true"><i /></div>;
}

// Raw HTML stays text and only links to files work: what is shown may come from a model or a file.
const md = new MarkdownIt({ html: false, linkify: false, breaks: true }).disable(["image", "link", "autolink"]).use(fileLinks);

export function Markdown({ text }: { text: string }) {
  return <div class="markdown" dangerouslySetInnerHTML={{ __html: md.render(text) }} />;
}

const SIGNS = { same: "", add: "+", del: "−" };

export function Diff({ lines }: { lines: DiffLine[] }) {
  return (
    <div class="diff">
      {lines.map((l, i) => <div key={i} class={l.op} data-sign={SIGNS[l.op]}>{l.text || " "}</div>)}
    </div>
  );
}

export const phaseName = (phase: Phase) => t(`phase.${phase}`);

// ---------- theme ----------

const systemDark = matchMedia("(prefers-color-scheme: dark)");
const system = signal(systemDark.matches);
systemDark.addEventListener("change", () => (system.value = systemDark.matches));

/** Follows the theme and state colours from the settings, on every page. */
effect(() => {
  const bar = settings.value?.bar;
  const theme = bar?.theme ?? "system";
  const root = document.documentElement;
  root.dataset.theme = theme === "system" ? (system.value ? "dark" : "light") : theme;
  for (const phase of ["working", "asking", "paused", "done", "error"] as const) {
    const own = bar?.colors[phase];
    if (own) root.style.setProperty(`--${phase}`, own);
    else root.style.removeProperty(`--${phase}`);
  }
});
