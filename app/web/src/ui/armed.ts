import { useEffect, useRef, useState } from "preact/hooks";

/** A little over the 500 ms of a double click, whose second half must not land on what just appeared. */
const ARM_MS = 600;

/** Whether a pointer made it, and not the keyboard, a screen reader or script. */
export const byHand = (e: { isTrusted: boolean; pointerType?: string }) => e.isTrusted && ["mouse", "touch", "pen"].includes(e.pointerType ?? "");

/**
 * For buttons that must not be pressed by mistake. They work a moment after they can be seen, and by mouse, touch and pen
 * only: Enter, Space, a screen reader's "press" and script all make a click, but none has a pointer behind it. Only a trusted
 * click of a pointer that was also pressed down here, after the wait, counts. Mouse or touch input that another program sends
 * looks the same as the user's.
 * @param ready false while there is nothing to answer yet
 * @param about what the buttons are for; the wait starts anew when it changes
 */
export function useArmed(ready = true, about?: string) {
  const [armed, setArmed] = useState(false);
  const pressed = useRef<EventTarget | null>(null);

  useEffect(() => {
    if (!ready) return;
    let timer = 0;
    // Counted from when it can be seen: frames are not drawn for a hidden window.
    const arm = () => {
      clearTimeout(timer);
      setArmed(false);
      pressed.current = null;
      if (!document.hidden) requestAnimationFrame(() => (timer = window.setTimeout(() => setArmed(true), ARM_MS)));
    };
    arm();
    document.addEventListener("visibilitychange", arm);
    return () => {
      clearTimeout(timer);
      document.removeEventListener("visibilitychange", arm);
    };
  }, [ready, about]);

  /** What such a button needs. */
  const by = (go: () => void) => ({
    tabIndex: -1,
    "aria-disabled": !armed,
    // Keeps the focus where the user was typing.
    onMouseDown: (e: MouseEvent) => e.preventDefault(),
    onPointerDown: (e: PointerEvent) => {
      pressed.current = armed && byHand(e) && e.button === 0 ? e.currentTarget : null;
    },
    onClick: (e: MouseEvent) => {
      const real = byHand(e as PointerEvent) && e.detail > 0 && pressed.current === e.currentTarget;
      pressed.current = null;
      if (real) go();
    },
  });
  return { armed, by };
}
