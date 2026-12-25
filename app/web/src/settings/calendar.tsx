import { ChevronLeft, ChevronRight } from "lucide-preact";
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import { t } from "../text";
import { apart, date } from "../text/format";
import { Button } from "../ui";

// Drawn here because the browser's own is a separate window, which would show up in screenshots.

/** A local date, YYYY-MM-DD: these compare as text. */
export type Day = string;

const two = (n: number) => String(n).padStart(2, "0");
const make = (y: number, m: number, d: number): Day => {
  const at = new Date(y, m, d);
  return `${at.getFullYear()}-${two(at.getMonth() + 1)}-${two(at.getDate())}`;
};
export const parts = (day: Day) => day.split("-").map(Number) as [number, number, number];
export const today = () => make(new Date().getFullYear(), new Date().getMonth(), new Date().getDate());
export const plus = (day: Day, days: number) => {
  const [y, m, d] = parts(day);
  return make(y, m - 1, d + days);
};
/** Days since Monday. */
export const weekday = (day: Day) => {
  const [y, m, d] = parts(day);
  return (new Date(y, m - 1, d).getDay() + 6) % 7;
};
/** 12 月 22 日, with the year where it is another one. */
export const say = (day: Day) => {
  const [y, m, d] = parts(day);
  const year = y === new Date().getFullYear() ? undefined : "numeric";
  return apart(date(new Date(y, m - 1, d), { year, month: "short", day: "numeric" }));
};

const clamp = (day: Day, min: Day, max: Day) => (day < min ? min : day > max ? max : day);

/** Two presses choose the first and the last day, in either order. Esc gives up. */
export function Calendar(p: { from: Day; to: Day; min: Day; max: Day; onPick: (from: Day, to: Day) => void; onClose: () => void }) {
  const [start, setStart] = useState<Day>();
  /** Where the arrows are, and the other end of what is being chosen. Its month is the one shown. */
  const [at, setAt] = useState(clamp(p.to, p.min, p.max));
  const grid = useRef<HTMLDivElement>(null);
  const moved = useRef(true);   // by a key, or just opened: the focus goes along
  useLayoutEffect(() => {
    if (moved.current) grid.current!.querySelector<HTMLElement>('[tabindex="0"]')?.focus();
    moved.current = false;
  }, [at]);

  const [y, m, d] = parts(at);
  const first = make(y, m - 1, 1);
  const next = make(y, m, 1);
  const days = Array.from({ length: parts(plus(next, -1))[2] }, (_, i) => plus(first, i));
  const [from, to] = start === undefined ? [p.from, p.to] : start < at ? [start, at] : [at, start];
  /** The same day of another month, or that month's last. */
  const turn = (by: number) => {
    const last = parts(make(y, m + by, 0))[2];
    setAt(clamp(make(y, m - 1 + by, Math.min(d, last)), p.min, p.max));
  };
  const pick = (day: Day) => {
    setAt(day);
    if (start === undefined) setStart(day);
    else p.onPick(start < day ? start : day, start < day ? day : start);
  };
  const key = (e: KeyboardEvent) => {
    const by = { ArrowLeft: -1, ArrowRight: 1, ArrowUp: -7, ArrowDown: 7 }[e.key];
    if (!by && e.key !== "PageUp" && e.key !== "PageDown") return;
    e.preventDefault();
    moved.current = true;
    if (by) setAt(clamp(plus(at, by), p.min, p.max));
    else turn(e.key === "PageUp" ? -1 : 1);
  };
  return (
    <div class="calendar" role="group" aria-label={t("calendar.label")} onKeyDown={(e) => e.key === "Escape" && (e.stopPropagation(), p.onClose())}>
      <header>
        <Button look="quiet" icon={<ChevronLeft size={16} />} label={t("calendar.before")} disabled={first <= p.min} onClick={() => turn(-1)} />
        <span aria-live="polite">{apart(date(new Date(y, m - 1), { year: "numeric", month: "long" }))}</span>
        <Button look="quiet" icon={<ChevronRight size={16} />} label={t("calendar.after")} disabled={next > p.max} onClick={() => turn(1)} />
      </header>
      <div class="days" ref={grid} onKeyDown={key}>
        {Array.from({ length: 7 }, (_, i) => <span key={i} aria-hidden="true">{date(new Date(2024, 0, 1 + i), { weekday: "narrow" })}</span>)}
        {days.map((day, i) => (
          <button key={day} type="button" style={i === 0 ? { gridColumn: weekday(day) + 1 } : undefined} disabled={day < p.min || day > p.max}
            class={day === from || day === to ? "end" : day > from && day < to ? "in" : undefined} aria-pressed={day >= from && day <= to}
            aria-label={say(day)} tabIndex={day === at ? 0 : -1} onClick={() => pick(day)}
            onPointerEnter={() => start !== undefined && day >= p.min && day <= p.max && setAt(day)}>
            {i + 1}
          </button>
        ))}
      </div>
      <p class="faint" role="status">{start === undefined ? t("calendar.first") : t("calendar.last", { day: say(start) })}</p>
    </div>
  );
}
