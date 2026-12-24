import { computed, effect, signal } from "@preact/signals";
import { onEvent, send, status } from "../link";
import type { Settings } from "../protocol";
import { go, tour } from "../tour";

// What the bar has to do with the first steps (see ../tour.ts); what it looks like is in Steps.tsx.

/** The user put the bar away. It goes on once they call for it again. */
export const tucked = signal(false);

const over = computed(() => status.value.phase === "idle" || status.value.phase === "done");

/** The example is to be sent now. */
export const sending = computed(() => tour.value === "say" && !tucked.value && over.value);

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

/** Where the user skipped the rest, to go on from there after all. Until they put that away, or begin with something. */
export const skipped = signal<Settings["tour"] | undefined>(undefined);
let was: Settings["tour"] = "off";
onEvent((e) => {
  if (e.type !== "settings") return;
  const { tour: now, hints } = e.settings;
  if (now !== "off") skipped.value = undefined;
  else if (was !== "off") {
    // The last of the first steps has told what the hint "stay" would.
    if (!hints.includes("stay")) skipped.value = was;
    // The first real task should not begin with the example.
    if (was === "do" && over.peek()) send({ type: "conversation.new" });
  }
  was = now;
});

// ---------- one line about what the user meets for the first time ----------

export type Hint = "confirm" | "away" | "files" | "jobs" | "talk" | "stay";
/** The one to show. hints.ts sees to it. */
export const hint = signal<Hint | undefined>(undefined);
