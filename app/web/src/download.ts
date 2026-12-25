import { signal } from "@preact/signals";
import { t } from "./text";
import { bytes } from "./text/format";

// How far a download is, in words. The core only says how much there is; how fast it goes is seen from that.

const OVER_MS = 5000;   // what came in this time counts, so that the number stays calm
const SOON_MS = 1500;   // before that it would be a guess

/** Watches one download. `saw` takes what the core says; `speed` is in bytes a second, null while that cannot be told. */
export function gauge() {
  const speed = signal<number | null>(null);
  let seen: { at: number; got: number }[] = [];
  return {
    speed,
    saw(going: boolean, got: number) {
      const at = performance.now();
      if (!going || got < (seen.at(-1)?.got ?? 0)) seen = [];
      if (going) seen = [...seen.filter((s) => at - s.at < OVER_MS), { at, got }];
      const from = seen[0];
      speed.value = from && at - from.at >= SOON_MS && got > from.got ? ((got - from.got) / (at - from.at)) * 1000 : null;
    },
  };
}

/** 320 MB / 1 GB */
export const amount = (got: number, total: number) => t("download.amount", { got: bytes(got), total: bytes(total) });

/** The same with how fast it goes and how long it will take, as soon as that can be told. */
export function progress(got: number, total: number, speed: number | null) {
  const parts = [amount(got, total)];
  if (speed) {
    const minutes = Math.ceil((total - got) / speed / 60);
    parts.push(t("download.speed", { speed: bytes(speed) }), minutes > 1 ? t("download.left", { minutes }) : t("download.leftSoon"));
  }
  return parts.join(" · ");
}
