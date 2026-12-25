import { Ellipsis } from "lucide-preact";
import type { ComponentChildren } from "preact";
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import { t } from "../text";
import { Button } from "../ui";

export interface Choice {
  name: string;
  icon: ComponentChildren;
  /** Works while the menu is open: a small letter, or the name of a key. */
  key: string;
  danger?: boolean;
  /** Why it cannot be done now. */
  not?: string;
  go: () => void;
}

/** Choices beside the mouse or a button. A click elsewhere, or Esc, puts them away. */
export function Menu({ label, at, choices, onClose }: { label: string; at: { x: number; y: number }; choices: Choice[]; onClose: () => void }) {
  const box = useRef<HTMLDivElement>(null);
  useLayoutEffect(() => {
    const el = box.current!;
    el.showPopover();
    const { width, height } = el.getBoundingClientRect();
    el.style.left = `${Math.max(4, Math.min(at.x, innerWidth - width - 4))}px`;
    el.style.top = `${at.y + height + 4 > innerHeight ? Math.max(4, at.y - height) : at.y}px`;
    el.focus();
  }, []);
  const pick = (c: Choice) => {
    if (c.not) return;
    box.current!.hidePopover();   // gives the focus back, which the choice may then take
    c.go();
  };
  const press = (e: KeyboardEvent) => {
    if (e.ctrlKey || e.altKey || e.metaKey) return;
    const items = [...box.current!.children] as HTMLElement[];
    const now = items.indexOf(document.activeElement as HTMLElement);
    const to = {
      ArrowDown: (now + 1) % items.length, ArrowUp: now <= 0 ? items.length - 1 : now - 1, Home: 0, End: items.length - 1,
    }[e.key];
    const choice = choices.find((c) => c.key === (e.key.length === 1 ? e.key.toLowerCase() : e.key));
    if (to === undefined && !choice) return;
    e.preventDefault();
    if (to !== undefined) items[to].focus();
    else pick(choice!);
  };
  return (
    <div ref={box} popover="auto" role="menu" class="menu glass" aria-label={label} tabIndex={-1} onKeyDown={press}
      onContextMenu={(e) => e.preventDefault()} onToggle={(e) => e.newState === "closed" && onClose()}>
      {choices.map((c) => (
        <button key={c.name} type="button" role="menuitem" class={c.danger ? "danger" : undefined} tabIndex={-1} aria-disabled={c.not !== undefined} onClick={() => pick(c)}>
          {c.icon}<span>{c.name}</span><kbd>{c.not ?? (c.key.length === 1 ? c.key.toUpperCase() : c.key)}</kbd>
        </button>
      ))}
    </div>
  );
}

/** A button that opens the less used choices for what it stands beside. */
export function More({ label, choices }: { label: string; choices: Choice[] }) {
  const [at, setAt] = useState<{ x: number; y: number }>();
  const wasOpen = useRef(false);
  return (
    <>
      {/* A press here while the menu is open has already closed it. */}
      <Button look="quiet" icon={<Ellipsis size={16} />} label={t("common.more")} aria-label={label} aria-haspopup="menu" aria-expanded={!!at}
        onPointerDown={() => (wasOpen.current = !!at)}
        onClick={(e: MouseEvent) => {
          const r = (e.currentTarget as Element).getBoundingClientRect();
          if (!wasOpen.current) setAt({ x: r.left, y: r.bottom + 2 });
          wasOpen.current = false;
        }} />
      {at && <Menu label={label} at={at} choices={choices} onClose={() => setAt(undefined)} />}
    </>
  );
}

/** Asks before something that cannot be undone. */
export function Sure({ title, about, yes, onYes, onClose }: { title: string; about: ComponentChildren; yes: string; onYes: () => void; onClose: () => void }) {
  const box = useRef<HTMLDialogElement>(null);
  useLayoutEffect(() => box.current!.showModal(), []);
  const close = () => box.current!.close();
  return (
    <dialog ref={box} class="sure" aria-labelledby="sure-title" onClose={onClose}>
      <h2 id="sure-title">{title}</h2>
      {about}
      <div class="choices">
        <Button autofocus onClick={close}>{t("common.cancel")}</Button>
        <Button look="danger" onClick={() => { close(); onYes(); }}>{yes}</Button>
      </div>
    </dialog>
  );
}
