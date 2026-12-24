import { computed, effect, signal } from "@preact/signals";
import { confirms, onEvent, settings, status } from "../link";
import { go, tour } from "../tour";
import { fresh, hasDraft, live, results } from "./state";
import { hint, skipped, type Hint } from "./tour";

// What the first steps leave out is told where the user first meets it: each once, and one in a task at most.

const JOBS_MS = 12000;   // the others go with what they are about

/** What was said while a key was held is in the box. */
const talked = signal(false);
onEvent((e) => {
  if (e.type === "mic.text") talked.value = true;
});
effect(() => {
  if (!hasDraft.value) talked.value = false;
});

const met: Record<Hint, () => boolean> = {
  confirm: () => confirms.value[0]?.kind === "action" && !confirms.value[0].draft,
  away: () => status.value.phase === "paused" && status.value.pause?.why === "away",
  files: () => results.value.some((r) => r.files?.length),
  jobs: () => live.value.length > 0,
  talk: () => talked.value,
  stay: () => status.value.phase === "done" && !fresh.value,
};

const next = computed(() => (tour.value !== "off" || skipped.value || !settings.value ? undefined
  : (Object.keys(met) as Hint[]).find((h) => !settings.value!.hints.includes(h) && met[h]())));

let last: number | null | undefined = null;   // the task that had one
effect(() => {
  if (hint.value && (tour.value !== "off" || !met[hint.value]())) hint.value = undefined;
  if (!next.value || hint.value || last === status.value.startedAt) return;
  last = status.value.startedAt;
  hint.value = next.value;
  go("off", [next.value]);
});
effect(() => {
  if (hint.value !== "jobs") return;
  const timer = setTimeout(() => (hint.value = undefined), JOBS_MS);
  return () => clearTimeout(timer);
});
