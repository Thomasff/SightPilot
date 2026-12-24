import { computed, effect, signal } from "@preact/signals";
import { conversation, onEvent, request, settings, status } from "../link";
import type { Settings } from "../protocol";

// The first steps with the assistant: it does a real task, and the program tells what the user can do meanwhile. How far
// they are stands in the settings (`tour`), as the manager's window shows the start of it. Here is what the bar knows of
// it by itself; what it looks like is in Steps.tsx.

export const EXAMPLE = "用计算器从 1 加到 30，点按钮一个一个加";
export const LESSON = "教我把计算器换成科学型，圈出来让我自己点";

export const tour = computed(() => settings.value?.tour ?? "off");

export function go(to: Settings["tour"], seen: string[] = []) {
  const { hints } = settings.peek()!;
  void request("settings.set", { patch: { tour: to, hints: [...new Set([...hints, ...seen])] } }).catch(() => undefined);
}

/** The user put the bar away. It goes on once they call for it again. */
export const tucked = signal(false);
/** They had it teach them a step already. */
export const taught = signal(false);

/** What was done and said in this task, from its first step on. */
const since = computed(() => {
  const items = conversation.value?.items ?? [];
  const first = items.findIndex((i) => i.kind === "step" && i.at >= (status.value.startedAt ?? Infinity));
  return first < 0 ? [] : items.slice(first);
});
/** They spoke up in the middle, which is what the example is there for. */
export const changed = computed(() => since.value.some((i) => i.kind === "user"));

/** A number for the example to stop at instead, that much ahead of where it is; none so close to its end, when it cannot
 *  be told how far it is, or in a task of the user's own. */
export function sooner(ahead: number) {
  if (status.value.task !== EXAMPLE || since.value.some((i) => i.kind === "step" && /^输入.*…”$/.test(i.text))) return undefined;   // cut short
  const plus = (text: string) => (text.startsWith("点击“加") ? 1 : text.startsWith("输入") ? text.split("+").length - 1 : 0);
  const at = 1 + since.value.reduce((n, i) => n + (i.kind === "step" ? plus(i.text) : 0), 0);
  const to = Math.max(15, Math.ceil((at + ahead) / 5) * 5);
  return to > 25 ? undefined : to;
}

/** What there is to tell now: how to say something, how to change one's mind, and what else to know in the end. */
export const stage = computed<"say" | "change" | "end" | undefined>(() => {
  const { phase } = status.value;
  const over = phase === "idle" || phase === "done";
  if (tucked.value) return undefined;
  if (tour.value === "say") return over ? "say" : undefined;
  if (tour.value !== "do") return undefined;
  if (over) return "end";
  return (phase === "working" || phase === "paused") && since.value.length > 0 && !changed.value && !taught.value ? "change" : undefined;
});

// Written or spoken, the task has begun.
const begun = computed(() => ["hold", "listen", "say"].includes(tour.value) && status.value.phase === "working");
effect(() => {
  if (begun.value) go("do");
});

// The app was closed in the middle. Only the example itself is told without the manager's window.
const stop = onEvent((e) => {
  if (e.type !== "settings") return;
  stop();
  if (!["off", "say"].includes(e.settings.tour)) go("off");
});

// ---------- one line about what the user meets for the first time ----------

export type Hint = "confirm" | "away" | "files" | "jobs" | "talk" | "stay";
/** The one to show. hints.ts sees to it. */
export const hint = signal<Hint | undefined>(undefined);
