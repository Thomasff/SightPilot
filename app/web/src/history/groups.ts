import { effect, signal } from "@preact/signals";

// How the user arranged the groups of the list: in which order they stand and which are folded.

interface Arranged { /** Empty until the user moves one. */ order: string[]; folded: string[] }

const KEEP = "history.groups";
function kept(): Arranged {
  try {
    const { order, folded } = JSON.parse(localStorage.getItem(KEEP)!);
    return { order: [...order], folded: [...folded] };
  } catch {
    return { order: [], folded: [] };
  }
}

export const arranged = signal(kept());
effect(() => localStorage.setItem(KEEP, JSON.stringify(arranged.value)));

export function fold(key: string) {
  const { order, folded } = arranged.value;
  arranged.value = { order, folded: folded.includes(key) ? folded.filter((k) => k !== key) : [...folded, key] };
}

/** In the user's order. Groups that are new to it come first, as they were. */
export function inOrder<G extends { key: string }>(groups: G[]): G[] {
  const { order } = arranged.value;
  return groups.slice().sort((a, b) => order.indexOf(a.key) - order.indexOf(b.key));
}

const START = 4;   // less than this is a click
const EDGE = 28;   // so near its edge the list scrolls

/**
 * Lets the user drag a group by its first line, which was just pressed, up and down among the others: the elements with
 * `data-group`, each with its lines in it. The others make room as soon as the dragged one covers half of their nearest line.
 * `onStart` is called once it is more than a click. Returns what ends this at once, with the group where it got to.
 */
export function drag(e: PointerEvent, list: HTMLElement, onStart: () => void): () => void {
  const line = e.currentTarget as HTMLElement;
  const own = line.closest<HTMLElement>("[data-group]");
  if (e.button !== 0 || !own || "sorting" in list.dataset) return () => {};
  const from = e.clientY;
  let y = from;
  let held: { land: () => void; finish: () => void } | undefined;

  const start = () => {
    const groups = [...list.querySelectorAll<HTMLElement>("[data-group]")];
    const at = groups.indexOf(own);
    const height = groups.map((g) => g.offsetHeight);
    const scrolled = list.scrollTop;
    const places = groups.map((g) => {
      const lines = [...g.querySelectorAll("[data-line]")].map((l) => l.getBoundingClientRect());
      const first = lines[0], last = lines.at(-1)!;
      return { top: first.top, bottom: last.bottom, firstHalf: (first.top + first.bottom) / 2, lastHalf: (last.top + last.bottom) / 2 };
    });
    const mine = places[at];
    let to = at;
    let frame = 0;
    const shift = (g: HTMLElement, by: number) => (g.style.transform = by ? `translateY(${by}px)` : "");

    // Where it is counts from where everything stood at the start, so going back undoes what going there did.
    const place = () => {
      const by = Math.max(places[0].top - mine.top, Math.min(y - from + list.scrollTop - scrolled, places.at(-1)!.bottom - mine.bottom));
      to = at;
      if (by > 0) while (to < groups.length - 1 && mine.bottom + by >= places[to + 1].firstHalf) to++;
      if (by < 0) while (to > 0 && mine.top + by <= places[to - 1].lastHalf) to--;
      groups.forEach((g, i) => shift(g, i === at ? by : i > at && i <= to ? -height[at] : i < at && i >= to ? height[at] : 0));
    };
    const follow = () => {
      const { top, bottom } = list.getBoundingClientRect();
      const past = y < from ? Math.min(0, y - top - EDGE) : Math.max(0, y - bottom + EDGE);
      if (past) list.scrollTop += Math.max(-14, Math.min(past / 3, 14));
      place();
      frame = requestAnimationFrame(follow);
    };
    const finish = () => {
      if (!held) return;
      held = undefined;
      cancelAnimationFrame(frame);
      delete list.dataset.sorting;
      delete own.dataset.held;
      for (const g of groups) g.style.transform = "";
      if (to === at) return;
      const order = groups.map((g) => g.dataset.group!);
      order.splice(to, 0, ...order.splice(at, 1));
      arranged.value = { ...arranged.value, order };
    };
    const land = () => {
      cancelAnimationFrame(frame);
      place();
      own.dataset.held = "landing";
      const passed = to > at ? height.slice(at + 1, to + 1) : height.slice(to, at).map((h) => -h);
      shift(own, passed.reduce((sum, h) => sum + h, 0));
      void Promise.allSettled(groups.flatMap((g) => g.getAnimations()).map((a) => a.finished)).then(finish);
    };
    held = { land, finish };
    list.dataset.sorting = "";
    own.dataset.held = "";
    onStart();
    follow();
  };

  const move = (m: PointerEvent) => {
    y = m.clientY;
    if (!held && Math.abs(y - from) >= START) start();
  };
  const deaf = () => {
    line.removeEventListener("pointermove", move);
    line.removeEventListener("lostpointercapture", end);
  };
  const end = () => (deaf(), held?.land());
  line.setPointerCapture(e.pointerId);
  line.addEventListener("pointermove", move);
  line.addEventListener("lostpointercapture", end);
  return () => (deaf(), held?.finish());
}
