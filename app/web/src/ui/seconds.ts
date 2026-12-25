import { useEffect, useState } from "preact/hooks";

/** Counts down to a moment, in whole seconds from the last one that has begun; undefined without one. */
export function useSeconds(until: number | undefined) {
  const [now, setNow] = useState(Date.now());
  useEffect(() => {
    if (until === undefined) return;
    setNow(Date.now());
    const timer = setInterval(() => setNow(Date.now()), 250);
    return () => clearInterval(timer);
  }, [until]);
  return until === undefined ? undefined : Math.max(1, Math.ceil((until - now) / 1000));
}
