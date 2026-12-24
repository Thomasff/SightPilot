import { useEffect, useRef, useState } from "preact/hooks";

/** A little over the 500 ms of a double click, whose second half must not land on what just appeared. */
const ARM_MS = 600;

/**
 * For buttons that must not be pressed by mistake. They work a moment after they can be seen, and by mouse only: Enter,
 * Space, a screen reader's "press" and script all make a click, but none has a real mouse behind it. Only a trusted click
 * with pointerType "mouse" that was also pressed down here, after the wait, counts.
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
      pressed.current = armed && e.isTrusted && e.pointerType === "mouse" && e.button === 0 ? e.currentTarget : null;
    },
    onClick: (e: MouseEvent) => {
      const real = e.isTrusted && e.detail > 0 && (e as PointerEvent).pointerType === "mouse" && pressed.current === e.currentTarget;
      pressed.current = null;
      if (real) go();
    },
  });
  return { armed, by };
}
