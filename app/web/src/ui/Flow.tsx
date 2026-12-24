import { useLayoutEffect, useState } from "preact/hooks";
import "./flow.css";

/** Colours that come over a microphone while it hears someone, and go again. They are not there otherwise, so nothing turns unseen. */
export function Flow({ on }: { on: boolean }) {
  const [there, setThere] = useState(false);
  useLayoutEffect(() => {
    if (on) setThere(true);
  }, [on]);
  if (!on && !there) return null;
  return <span class={on ? "flow on" : "flow"} onTransitionEnd={() => on || setThere(false)}><i /><i /><i /></span>;
}
