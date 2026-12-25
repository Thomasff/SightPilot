import { computed } from "@preact/signals";
import { conversation, request, settings, status } from "./link";
import type { Settings } from "./protocol";
import { t } from "./text";

// The first steps with the assistant: it does a real task, and the program tells what the user can do meanwhile. How far
// they are stands in the settings (`tour`). The bar has the user send the example (bar/tour.ts); all else is shown by the
// manager's window (welcome/), which stays beside the task. Here is what both know of it.

export const example = computed(() => t("tour.example"));
/** Something is left to do whichever way the calculator is: it keeps what the last lesson made of it. */
export const lesson = computed(() => t("tour.lesson"));

export const tour = computed(() => settings.value?.tour ?? "off");

export function go(to: Settings["tour"], seen: string[] = []) {
  const { hints } = settings.peek()!;
  void request("settings.set", { patch: { tour: to, hints: [...new Set([...hints, ...seen])] } }).catch(() => undefined);
}

/** What was done and said in this task, from its first step on. */
export const since = computed(() => {
  const items = conversation.value?.items ?? [];
  const first = items.findIndex((i) => i.kind === "step" && i.at >= (status.value.startedAt ?? Infinity));
  return first < 0 ? [] : items.slice(first);
});
/** They spoke up in the middle, which is what the example is there for. */
export const changed = computed(() => since.value.some((i) => i.kind === "user"));

/** A number for the example to stop at instead, that much ahead of where it is; none before it began or so close to its
 *  end, when it cannot be told how far it is, or in a task of the user's own. */
export function sooner(ahead: number) {
  if (status.value.task !== example.value || since.value.length === 0 || since.value.some((i) => i.kind === "step" && /^输入.*…”$/.test(i.text))) return undefined;   // cut short
  // As the core words its steps, whatever the language here.
  const plus = (text: string) => (text.startsWith("点击“加") ? 1 : text.startsWith("输入") ? text.split("+").length - 1 : 0);
  const at = 1 + since.value.reduce((n, i) => n + (i.kind === "step" ? plus(i.text) : 0), 0);
  const to = Math.max(15, Math.ceil((at + ahead) / 5) * 5);
  return to > 25 ? undefined : to;
}
