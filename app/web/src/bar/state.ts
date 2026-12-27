import { batch, computed, effect, signal, untracked } from "@preact/signals";
import { confirms, connected, conversation, jobs, mic, onEvent, proposals, request, runs, send, settings, status, update, voiceModel } from "../link";
import type { Item, Job, Phase } from "../protocol";
import { t } from "../text";
import { changed, example, go, sooner, tour } from "../tour";
import { allowMic, coming, hears, percent } from "../voice";
import { hint, sending, skipped, tucked } from "./tour";
import type { Shape } from "./width";

// What the bar page itself remembers: the draft, whether the box has the focus, what is unfolded, and what to say in
// passing. Everything else comes from the core.

/** The task is over, or there never was one. */
export const over = computed(() => status.value.phase === "idle" || status.value.phase === "done");

export const panelOpen = signal(false);
export const hovered = signal(false);
/** The user has the idle bar open to say something. */
export const opened = signal(false);

/** The end of a task the user has put away; the bar then looks fresh. */
const putAway = signal<number | undefined>(undefined);
export const fresh = computed(() => {
  const s = status.value;
  return s.phase === "idle" || (s.phase === "done" && s.endedAt === putAway.value);
});

/** What is said next goes on with an earlier conversation. */
export const ongoing = computed(() => (conversation.value?.items.length ?? 0) > 0);

// ---------- putting away what is only there to be read ----------

const JUST_CAME_MS = 1000;

const folded = signal<string | undefined>(undefined);
/** The answer to show, unless the user has put it away. One put away while it was being written stays away as it grows. */
export const answer = computed(() => {
  const { reply } = status.value;
  const away = folded.value !== undefined && reply?.startsWith(folded.value);
  return !panelOpen.value && !fresh.value && !away ? reply : undefined;
});

const seenEnd = signal<number | undefined>(undefined);
/** The task is over and the user has put away how it ended. */
export const seen = computed(() => status.value.phase === "done" && status.value.endedAt === seenEnd.value);

let cameAt = 0;
const answers = computed(() => conversation.value?.items.filter((i) => i.kind === "reply").length);
const showAgain = () => {
  folded.value = undefined;
  cameAt = performance.now();
};
effect(() => {
  // An answer that was put away may be given again later, in the same words. Not so one that is only now complete.
  answers.value;
  if (!status.peek().writing) showAgain();
});
let replied: string | undefined;
effect(() => {
  const { reply } = status.value;
  if (replied === undefined || !reply?.startsWith(replied)) showAgain();
  replied = reply;
});

type Result = Extract<Item, { kind: "result" }>;
/** Results the user has not put away yet, by their ids, and all there ever were in this conversation. */
const came = signal<string[]>([]);
let known: { of?: string; ids: Set<string> } = { ids: new Set() };
/** What came of jobs, or of the files the task changed. While a task goes on they are only noted in the panel. */
export const results = computed(() => (over.value && !panelOpen.value && came.value.length > 0
  ? (conversation.value?.items.filter((i) => i.kind === "result" && came.value.includes(i.id)) ?? []) as Result[] : []));
onEvent((e) => {
  if (e.type === "conversation") {
    const { id, items } = e.conversation;
    // It also comes when only its title changed.
    if (id !== known.of) came.value = [];
    known = { of: id, ids: new Set(items.filter((i) => i.kind === "result").map((i) => i.id)) };
  }
  // It comes again when a file was put back.
  if (e.type === "item" && e.item.kind === "result" && !known.ids.has(e.item.id)) {
    known.ids.add(e.item.id);
    came.value = [...came.value, e.item.id];
    cameAt = performance.now();
  }
});

export function foldAnswer() {
  folded.value = status.peek().reply;
}

/** Leaves only the row itself, and what waits for the user: a confirmation, a question, an error. */
export function fold() {
  panelOpen.value = false;
  explaining.value = false;
  hint.value = undefined;
  if (news.peek() !== "update") dropNews();
  foldAnswer();
  if (over.peek()) came.value = [];
  if (status.peek().phase === "done") seenEnd.value = status.peek().endedAt;
}

onEvent((e) => {
  if (e.type !== "host.outside") return;
  opened.value = false;
  // What came up only just now was not what the press was about.
  if (performance.now() - cameAt < JUST_CAME_MS) panelOpen.value = false;
  else fold();
});

// ---------- in the background ----------

/** Of the jobs, those that go on. */
export const live = computed(() => jobs.value.filter((j) => j.state !== "left" && j.state !== "offer"));

/** The task here that broke off, while the bar still tells of that. The panel lists it by itself. */
export const broken = computed(() => (status.value.phase === "done" && status.value.outcome === "failed" && !seen.value && !fresh.value && !panelOpen.value
  ? jobs.value.find((j) => j.id === "main" && j.state === "left" && j.conversation === conversation.value?.id) : undefined));

/** Nobody but the user has the mouse: there is no task, or it only waits for a job. */
export const free = computed(() => over.value || !!status.value.waiting);

const nameOf = (j: Job) => `${j.conversation} ${j.id} ${j.question}`;
/** Questions the user does not want to answer now. */
const later = signal<ReadonlySet<string>>(new Set());

/** What a job asks, unless something else is asked first. */
export const inquiry = computed(() => (confirms.value.length > 0 || status.value.phase === "asking" || status.value.phase === "error" ? undefined
  : live.value.find((j) => j.state === "asking" && j.question && !later.value.has(nameOf(j)))));
const inquired = computed(() => inquiry.value && nameOf(inquiry.value));

/** A job is done and asks whether to go on. Not in the middle of a task: that has the mouse. */
export const offer = computed(() => (free.value && confirms.value.length === 0 && !inquiry.value ? jobs.value.find((j) => j.state === "offer") : undefined));

/** The question the box is for. By itself only where there is no task the words could be for, and never for words that
 *  were begun before it was asked. */
const target = signal<string | undefined>(undefined);
export const answering = computed(() => (target.value !== undefined && target.value === inquired.value ? inquiry.value : undefined));

export function postpone(j: Job) {
  later.value = new Set([...later.value, nameOf(j)]);
}

/** Takes the box for this question. */
export function answerTo(j: Job) {
  batch(() => {
    openBox();
    later.value = new Set([...later.value].filter((name) => name !== nameOf(j)));
    target.value = nameOf(j);
  });
}

/** What the row tells while no task is worked on, but something goes on or waits for the user. `busy`: the first, and it is being worked on. */
export const background = computed<{ phase: Phase; text: string; busy?: boolean } | undefined>(() => {
  if (!over.value) return undefined;
  if (confirms.value.length > 0) return confirms.value[0].draft ? { phase: "working", text: t("state.writing"), busy: true } : { phase: "asking", text: t("state.confirm") };
  if (inquiry.value || offer.value) return { phase: "asking", text: t("phase.asking") };
  const job = busiest.value;
  return job && { phase: job.state === "asking" && job.question ? "asking" : "working", text: doing(job), busy: works(job) };
});
/** The one to tell of where there is room for one. */
export const busiest = computed(() => live.value.find((j) => j.state === "working") ?? live.value[0]);

/** Somebody is at it: neither the user nor its turn is waited for. */
export const works = (j: Job) => j.state === "working" || (j.state === "asking" && !j.question);

export function doing(j: Job) {
  if (j.state === "queued") return t("bar.job.queued");
  if (j.state === "asking") return j.question ? t("phase.asking") : t("bar.job.asksAssistant");
  if (j.state === "offer") return t("bar.job.done");
  return j.action ?? j.title;
}

// ---------- the input box ----------

export const draft = signal("");
/** The box itself, for where the caret is. */
export const box: { current: HTMLTextAreaElement | null } = { current: null };
/** The box has the focus, or is about to: it may still have to be shown, and the window activated. */
export const typing = signal(false);
export const hasDraft = computed(() => draft.value.trim() !== "");

let composing = false;
let told = { focused: false, text: false };
const written = () => composing || draft.peek() !== "";

function tell() {
  const now = { focused: typing.peek(), text: written() };
  if (now.focused === told.focused && now.text === told.text) return;
  told = now;
  send({ type: "input", ...now });
}

// The core may still hold a task for a draft that went with an earlier load of this page.
effect(() => {
  if (!connected.value) return;
  told = { focused: typing.peek(), text: written() };
  send({ type: "input", ...told });
});

export function setComposing(on: boolean) {
  composing = on;
  tell();
}

export function setDraft(text: string) {
  draft.value = text;
  tell();
}

// The keyboard was asked for and is still here. Giving it back is only right while it is: by now the user may be
// working elsewhere. Being given it takes the focus away for a moment, which does not count.
let active = false;
window.addEventListener("blur", () => setTimeout(() => (active &&= document.hasFocus()), 200));

const COMING_MS = 500, SETTLED_MS = 50;
let askedAt = -Infinity;

export function openBox() {
  active = true;
  askedAt = performance.now();
  send({ type: "host.focus", on: true });
  boxEntered();
}

/** The focus is in the box. It is not asked for here: being given it makes the box lose and regain the focus, and
 *  asking again each time would never end. False when nobody asked: a click on a button makes the browser put the
 *  focus into the box, and the shell is about to take the keyboard away again. */
export function boxEntered() {
  if (!active) return false;
  const already = typing.peek();
  typing.value = true;
  opened.value = over.peek();
  if (!already) suggest();
  tell();
  return true;
}

/** What the first steps put in the box while the assistant works, or the user said to try it. Left there, it would hold
 *  up the task, or be in the way of the example. */
let filled: string | undefined;
/** The first steps have the user try to say something. */
const trying = () => ["hold", "listen"].includes(tour.peek());

/** The first steps have what to say in the box already. */
function suggest() {
  tucked.value = false;
  const empty = draft.peek() === "";
  if (tour.peek() === "try" && over.peek()) {
    if (ongoing.peek()) send({ type: "conversation.new" });
    go(hears.peek() || coming.peek() ? "hold" : "say");   // who will not talk has nothing to try there
  } else if (sending.peek() && empty) draft.value = example.peek();
  else if (tour.peek() === "do" && !over.peek() && !changed.peek() && empty && !settings.peek()!.mic.enabled) {
    const number = sooner(2);
    if (number) draft.value = filled = t("tour.sooner", { number });
  }
}

// They went on with the box still open.
effect(() => {
  const at = tour.value;
  if (at === "do") return;
  if (draft.peek() === filled || (at === "off" && draft.peek() === example.peek())) {
    filled = undefined;
    setDraft("");
  }
  // The manager's window says that it is there, whether or not the box has the focus just now.
  if (at === "say") {
    suggest();
    tell();
  }
});

// It was said instead of sent.
effect(() => {
  if (tour.value === "do" && draft.peek() === example.peek()) draft.value = "";
});

/** The first time the window is given the keyboard, the browser moves the focus on from the box to a button. Nobody
 *  pressed Tab that soon, so the box takes it back, unless another window has it. */
export function boxBlurred() {
  if (!active || performance.now() - askedAt > COMING_MS) return boxLeft();
  setTimeout(() => {
    if (active && document.hasFocus()) box.current!.focus();
    else boxLeft();
  }, SETTLED_MS);
}

/** The focus went elsewhere by itself, so it is not given back. */
export function boxLeft() {
  if (!typing.peek()) return;
  typing.value = false;
  composing = false;
  if (!hasDraft.peek() || draft.peek() === filled) draft.value = "";
  filled = undefined;
  tell();
}

export function giveFocusBack() {
  boxLeft();
  (document.activeElement as HTMLElement | null)?.blur();
  if (active) send({ type: "host.focus", on: false });
  active = false;
}

effect(() => {
  const asked = inquired.value;
  // Words in the box stay for whom they were begun.
  if (typing.value || hasDraft.value) return;
  target.value = over.value ? asked : undefined;
});

/** Says something and leaves the box. The core takes the words before it hears that the box is empty. */
export function say(text: string, keepDraft = false) {
  skipped.value = undefined;
  send({ type: "say", text });
  if (!keepDraft) draft.value = "";
  // Being spoken to makes the core forget the box, so a draft that stays is reported anew.
  if (keepDraft && hasDraft.peek()) told = { focused: false, text: false };
  boxLeft();
  tell();
  giveFocusBack();
}

export function submit() {
  const text = draft.value.trim();
  const job = answering.value;
  if (!text) return;
  if (trying() && filled !== undefined) {   // only said to try it
    draft.value = "";
    giveFocusBack();
    if (tour.peek() === "hold") go("listen");
    return;
  }
  if (!job) return say(text);
  send({ type: "job.answer", conversation: job.conversation, id: job.id, text });
  draft.value = "";
  boxLeft();
  tell();
  giveFocusBack();
}

/** Goes on with the work, giving up the draft. */
export function resume() {
  send({ type: "resume" });
  draft.value = "";
  giveFocusBack();
  tell();
}

/** Leaves only the small bar, as if there had been no task. */
function clear() {
  shrink();
  putAway.value = status.value.endedAt;
}

/** Puts everything away and leaves. Where the microphone is always on the small bar stays, to show that it listens. */
export function hide() {
  tucked.value = true;
  clear();
  if (settings.value?.mic.enabled) return;
  // A window that is gone never hears that the mouse went.
  leave();
  send({ type: "host.hide" });
}

/** The hotkey opens the box. Where that is open already it puts the bar away, or only the box while something goes on. */
export function called() {
  if (holding) return;
  if (!typing.peek()) openBox();
  else if (over.peek() && !waitsForUser.peek()) hide();
  else giveFocusBack();
}

export function escape() {
  if (holding) talkEnds(true);
  else if (explaining.value) explaining.value = false;
  else if (over.value && !waitsForUser.value) hide();
  else if (typing.value) giveFocusBack();
  else if (panelOpen.value) {
    fold();
    giveFocusBack();
  }
}

/** Something would never be answered if the bar went away. */
const waitsForUser = computed(() => confirms.value.length > 0 || !!inquiry.value || !!offer.value);

// Work that starts again after a question or an error must hear of a draft written meanwhile.
let before = status.peek().phase;
onEvent((e) => {
  if (e.type !== "status") return;
  const { phase } = e.status;
  if (!over.peek()) opened.value = false;
  if (!over.peek() && (before === "idle" || before === "done")) came.value = [];
  if (phase === "done" && before !== "done") {
    passed.value = null;
    cameAt = performance.now();
  }
  if (phase === "working" && before !== "working" && (typing.peek() || hasDraft.peek())) {
    told = { focused: false, text: false };
    tell();
  }
  before = phase;
});

// ---------- holding to talk ----------

const PRESS_MS = 300;   // shorter is a click, unless it was waited for already

/** What was said is on its way into the box. */
export const recognizing = computed(() => mic.value.state === "recognizing");
export const talking = computed(() => mic.value.state === "talking");
let holding = false;
let talkedFrom = 0;
let nearing = false;
/** Where the caret was as the talking began: with the mouse held on the box, moving it selects text meanwhile. */
let spot = { text: "", start: 0, end: 0 };

/** A press that may become holding to talk. Only where the microphone is open anyway: it is not opened for every click.
 *  @param toMic the press is on the microphone, and has it opened either way */
export function near(on: boolean, toMic = false) {
  const { state } = mic.peek();
  const open = ["listening", "hearing", "automuted"].includes(state) || (toMic && state === "off" && settings.peek()!.mic.known);
  if (on === nearing || (on && !(open && hears.peek()))) return;
  nearing = on;
  send({ type: "mic.near", on });
}

/** @param waited the press has lasted long enough to be no click */
export function talk(waited = false) {
  if (holding) return;
  if (!hears.peek()) return lack(false);
  holding = true;
  nearing = false;
  talkedFrom = waited ? -Infinity : performance.now();
  const { value: text, selectionStart: start, selectionEnd: end } = box.current!;
  spot = { text, start, end };
  openBox();
  send({ type: "mic.talk", on: true });
}

export function talkEnds(cancel = false) {
  if (!holding) return;
  holding = false;
  const short = performance.now() - talkedFrom < PRESS_MS;
  send({ type: "mic.talk", on: false, cancel: cancel || short });
  if (short && !cancel) pass(t("bar.box.holding"));
}

/** Puts what was said where the caret is, in place of what is selected, or of what the first steps had put there. */
function insert(words: string) {
  const el = box.current!;
  const { start, end } = tour.peek() !== "off" && [example.peek(), filled].includes(el.value) ? { start: 0, end: el.value.length }
    : spot.text === el.value ? spot : { start: el.selectionStart, end: el.selectionEnd };
  const gap = (a: string, b: string) => (/[a-z0-9]{2}/i.test(a + b) ? " " : "");
  const [before, after] = [el.value.charAt(start - 1), el.value.charAt(end)];
  el.setRangeText(gap(before, words.charAt(0)) + words + gap(words.slice(-1), after), start, end, "end");
  if (trying() && start === 0 && after === "") filled = el.value;
  setDraft(el.value);
}

onEvent((e) => {
  if (e.type === "host.talk") e.on ? talk(e.waited) : talkEnds(e.cancel);
  if (e.type === "host.unfocused") boxLeft();
  if (e.type === "mic.text") insert(e.text);
  // Done as after Enter. Words begun in the meantime stay, and so does the box.
  if (e.type === "mic.taken" && typing.peek() && !written()) giveFocusBack();
});

// ---------- having it always listen ----------

/** What has to be told first: what it means to have it always listen, or that the model that understands speech is not there. */
export const explaining = signal<false | "listening" | "voice">(false);

const ASKED = "voice";   // among the hints, as it is told by itself only once: the right Ctrl key is held for other things too

/** The user wants to talk, and cannot yet.
 *  @param plainly they clicked the microphone, which has no other meaning */
function lack(plainly: boolean) {
  if (coming.peek()) return pass(voiceModel.peek()!.state === "downloading" ? t("voice.notYet", { percent: percent.peek() }) : t("voice.soon"));
  if (explaining.peek() === "voice") return plainly ? void (explaining.value = false) : undefined;
  const asked = settings.peek()!.hints.includes(ASKED);
  if (!plainly && asked) return pass(t("voice.lacking"));
  explaining.value = "voice";
  passed.value = null;
  cameAt = performance.now();
  if (!asked) void request("settings.set", { patch: { hints: [...settings.peek()!.hints, ASKED] } }).catch(() => undefined);
}

export function listenAlways(on: boolean) {
  explaining.value = false;
  if (on && typing.peek() && written()) giveFocusBack();   // or it would be on, and not listen
  request("settings.set", { patch: { mic: { enabled: on } } }).catch((e: Error) => pass(e.message));
}

/** A click on the microphone. */
export function clickMic() {
  const { state, by, denied } = mic.peek();
  const { enabled, known } = settings.peek()!.mic;
  if (state === "talking" || state === "recognizing") return;
  if (!hears.peek()) return lack(true);
  if (denied) {
    allowMic().catch((e: Error) => pass(e.message));
    if (state === "off") mic.value = { state };   // the core tells of it only after someone tried to talk: the next click is an ordinary one
    return;
  }
  if (state === "failed") send({ type: "mic.restart" });
  else if (state === "automuted") {
    // Not off, but heard after all. What is in the box stays there.
    if (by) send({ type: "mic.anyway" });
    if (typing.peek() && written()) giveFocusBack();
  } else if (enabled || known || tour.peek() === "listen") listenAlways(!enabled);   // the first steps have told it
  else explaining.value = explaining.value ? false : "listening";
}

/** The user goes on with the first steps after all. */
export function unskip() {
  const to = skipped.peek()!;
  go(to);
  if (to === "say") openBox();   // where the example goes
}

/** The first steps have something to tell here. Whatever waits for the user comes before. */
export const touring = computed(() => (sending.value || !!skipped.value) && !panelOpen.value && !explaining.value && !waitsForUser.value);

// ---------- what happened to the program itself ----------

/** Since the user is no longer kept from talking. Not told to who was waiting for it in the first steps. */
const voiceCame = signal(false);
let voiceWas = voiceModel.peek()?.state;
onEvent((e) => {
  if (e.type !== "voiceModel") return;
  if (e.state === "ready" && voiceWas && voiceWas !== "ready" && voiceWas !== "moving" && settings.peek()?.welcomed && !trying()) voiceCame.value = true;
  if (e.state !== "ready") voiceCame.value = false;
  if ((e.state === "downloading" || e.state === "ready") && explaining.peek() === "voice") explaining.value = false;
  voiceWas = e.state;
});
effect(() => {
  if (talking.value) voiceCame.value = false;
});
const knowsUpdated = signal(false);

export const news = computed(() => (update.value?.state === "counting" ? "update"
  : panelOpen.value || explaining.value || tour.value !== "off" || skipped.value || waitsForUser.value || !over.value ? undefined
  : voiceCame.value ? "voice" : update.value?.state === "done" && !knowsUpdated.value ? "updated" : undefined));

export function dropNews() {
  if (news.peek() === "voice") voiceCame.value = false;
  else if (news.peek() === "updated") knowsUpdated.value = true;
}

// ---------- remarks in passing ----------

const NEWEST = 10;

const passed = signal<string | null>(null);
const aloud = signal(false);
/** What the user is saying, as far as it was made out. It stays until the core has more to tell. */
const saidSoFar = computed(() => {
  const { draft } = mic.value;
  // The newest words are the ones to look at, and the bar has room for about this many.
  return draft && draft.length > NEWEST ? "…" + draft.slice(-NEWEST) : draft;
});

/** Shown for a moment in place of the action. */
export const passing = computed(() => (saidSoFar.value ? t("bar.heardSoFar", { words: saidSoFar.value }) : passed.value));
/** It is about what was said to the microphone, and not from the assistant. */
export const spoken = computed(() => !!saidSoFar.value || aloud.value);
let passingTimer: number | undefined;

function pass(text: string, toMic = true) {
  aloud.value = toMic;
  passed.value = text;
  clearTimeout(passingTimer);
  passingTimer = window.setTimeout(() => (passed.value = null), 4000);
}

effect(() => {
  // What was heard before must not come back should nothing come of this.
  if (saidSoFar.value) passed.value = null;
});

const notice = computed(() => status.value.notice);
effect(() => {
  if (notice.value) pass(notice.value, false);
});
/** Not again when the language changes. */
const once = (text: () => string) => untracked(() => pass(text()));
const heard = computed(() => mic.value.heard);
effect(() => {
  if (heard.value) once(() => t("bar.heard", { words: heard.value! }));
});
const unclear = computed(() => mic.value.unclear);
effect(() => {
  if (unclear.value) once(() => t(mic.value.denied ? "bar.micDenied" : unclear.value === "cut" ? "bar.cut" : "bar.unclear"));
});
const failed = computed(() => mic.value.state === "failed");
effect(() => {
  if (failed.value) once(() => t(mic.value.denied ? "bar.micDenied" : mic.value.retrying ? "bar.micRetrying" : "bar.micFailed"));
});
const ignored = computed(() => mic.value.ignored);
effect(() => {
  if (ignored.value && aloud.peek()) passed.value = null;
});
const unjudged = computed(() => mic.value.unjudged);
effect(() => {
  if (unjudged.value) once(() => t("bar.unjudged", { words: unjudged.value! }));
});

const until = computed(() => status.value.pause?.until);
/** Until a paused task goes on by itself, where the core said when. */
export const secondsLeft = signal<number | null>(null);
effect(() => {
  const at = until.value;
  if (at === undefined) return;
  let timer: number;
  const tick = () => {
    const ms = at - Date.now();
    secondsLeft.value = Math.max(1, Math.ceil(ms / 1000));
    if (ms > 1000) timer = window.setTimeout(tick, ms % 1000 || 1000);
  };
  tick();
  return () => {
    clearTimeout(timer);
    secondsLeft.value = null;
  };
});

// ---------- how wide it is ----------

/** Memories to decide on, offered at the end of a task. */
export const offering = computed(() => tour.value === "off" && status.value.phase === "done" && !fresh.value && !seen.value && proposals.value > 0);

/** Commands in the background, shown after a task was stopped, and whenever the bar is opened. The panel lists them itself. */
export const running = computed(() => (runs.value.length > 0 && over.value && !panelOpen.value && (!(fresh.value || seen.value) || opened.value) ? runs.value : []));

/** How many things go on beside the task, and are not told of otherwise. */
export const beside = computed(() => (over.value ? 0 : runs.value.length + live.value.length - (status.value.waiting && live.value.length > 0 ? 1 : 0)));

/** What the model says while it works, where the user wants to see it. */
export const saying = computed(() => (settings.value?.bar.show.say && !over.value && confirms.value.length === 0 ? status.value.say : undefined));

/** The microphone button is held: the bar keeps its shape, so that the button stays under the mouse. */
export const gripped = signal<Shape | null>(null);

export const shape = computed<Shape>(() => {
  if (gripped.value) return gripped.value;
  const { phase } = status.value;
  // A draft that holds up a task needs room for the button that gives it up.
  const stuck = phase === "paused" && hasDraft.value && !typing.value;
  // It comes and goes with every step, and the bar should not.
  const talkative = phase === "working" && settings.value?.bar.show.say;
  if (panelOpen.value || confirms.value.length > 0 || phase === "asking" || phase === "error" || answer.value !== undefined
    || broken.value || inquiry.value || offer.value || explaining.value || touring.value || hint.value || news.value || results.value.length > 0 || offering.value || running.value.length > 0 || talkative || stuck) return "wide";
  if (typing.value || talking.value || recognizing.value || passing.value || phase === "paused") return "open";
  if (!over.value || background.value) return hasDraft.value ? "open" : "work";
  return opened.value ? "open" : "small";
});

/** Where the bar ends on the right in the page, once it has come to rest. `steady`: there is room to open to the right, so
 *  nothing in it moves away from the mouse. */
export const end = { at: 0, steady: true };
/** Where it ended as the user unfolded the panel. It grows to the left then, and the key stays under the mouse. */
export const held = signal<number | null>(null);

export function unfold() {
  held.value = end.at;
  panelOpen.value = true;
}
effect(() => {
  if (!panelOpen.value) held.value = null;
});

const AWAY_MS = 1500;

/** The user made it small with the mouse on it: it does not open again before the mouse has been away. */
let spent = false;

export function enter() {
  hovered.value = true;
}

export function leave() {
  hovered.value = false;
  spent = false;
}

/** The mouse rests on the small bar. */
export function reach() {
  if (!spent && over.peek()) opened.value = true;
}

/** Back to the small bar. A draft stays in it. */
export function shrink() {
  skipped.value = undefined;
  giveFocusBack();
  fold();
  opened.value = false;
  spent = hovered.peek();
}

const deserted = computed(() => opened.value && !hovered.value && !typing.value && !panelOpen.value);
effect(() => {
  if (!deserted.value) return;
  const timer = setTimeout(() => (opened.value = false), AWAY_MS);
  return () => clearTimeout(timer);
});

// ---------- after the end ----------

// Nothing to read and nobody looking: only the small bar is left, for what comes next. A failure or an answer stays until
// the user has put it away.
const stale = computed(() => {
  const s = status.value;
  // Who stopped a task may want to end the command it left as well.
  const leftRunning = s.outcome === "stopped" && runs.value.length > 0;
  const nothingToRead = seen.value || (s.phase === "done" && s.outcome !== "failed" && !s.reply && !leftRunning);
  return !fresh.value && nothingToRead && !touring.value && !hint.value && !news.value && !background.value && results.value.length === 0 && !hovered.value && !typing.value && !hasDraft.value && !panelOpen.value;
});
effect(() => {
  if (!stale.value) return;
  const timer = setTimeout(clear, offering.value ? 10000 : 5000);
  return () => clearTimeout(timer);
});
