import { effect, signal } from "@preact/signals";
import { onEvent, proposals, request } from "../link";
import type { DiffLine, Item } from "../protocol";
import { t } from "../text";

// What the memory page asks of the core ("memory." messages, answered by MemoryService.cs), and what it holds while the
// user works on it. The files are the only record: after every change, here or elsewhere, everything is read again.
//
//   memory.list       {}                          Overview
//   memory.open       { page }                    PageData
//   memory.proposals  {}                          Proposal[]
//   memory.restore    { page, path? }             Offer
//   memory.discard    { id }
//   event memory.changed                          read again
// Talking to the assistant, on each page in a conversation of its own. What it changes is kept in the core until the user
// saves it. A conversation, and the changes of all, come as events, whole, on every change:
//   memory.say        { page, text }
//   memory.again      { page }                    answer the last words once more, after an error
//   memory.stop       { page }
//   memory.new        { page }                    forget the conversation and the changes made in it
//   memory.undo       { ref? }                    drop one change, or all
//   event memory.chat, memory.draft               Chat, DraftChange[]
// These change files and answer { ok } or, if a file is no longer what the page saw, { conflict } with nothing written:
//   memory.save       { id, path, mark, text } or, for a new one, { page, kind, text }
//   memory.delete     { id, path, mark }
//   memory.apply      { id }                      writes an Offer; { gone } if it is no longer known
//   memory.commit     {}                          writes the assistant's changes
//   memory.keep       { path }                    stay with an edited original though there is a newer one
//   memory.seen       { page, id? }
//   memory.decide     { name, mark, yes, text? }  { ok, path }: the page it went to
//   memory.words.save { page, mark, words }        all of a page's words
//   memory.rule.save { mark, index?, rule }, .delete { mark, index }, .switch { mark, index, on }, .default { id | ids, on }

/** "proposals", "prefs", "flows" or "app:excel". An app may be asked for by any of its names. */
export type PageId = string;

export interface Overview { apps: { id: string; name: string; fresh: number }[] }

export interface Entry {
  id: string;
  path: string;
  /** The state of its file, sent back with every change. */
  mark: string;
  from: "preinstalled" | "self" | "user";
  kind: "experience" | "preference";
  title: string;
  text: string;
  date?: string;
  fresh: boolean;
  /** Of a preinstalled one: edited by the user; outdated: and there is a newer original. */
  changed?: "edited" | "outdated";
  /** Put away by the model, as there were too many: it only knows how many there are. */
  shelved?: boolean;
}

export interface RuleForm { what: string; names: string[]; keys: string[]; app?: string; then: "block" | "ask" }
export interface Rule extends Partial<RuleForm> {
  what: string;
  then: "block" | "ask";
  key: string;
  /** Its place in the file. The built-in ones have an id instead. */
  index?: number;
  id?: string;
  also?: string;
  on: boolean;
  everywhere: boolean;
}

export interface PageData {
  page: PageId;
  name: string;
  entries: Entry[];
  bad: { path: string; why: string }[];
  canAdd: boolean;
  /** For an app: what its window titles contain. */
  title?: string;
  restorable: boolean;
  rules?: Rule[];
  rulesMark?: string;
  rulesBad?: string;
  /** What helps the speech recognizer with spelling, on every page but the flows. */
  words?: string[];
  /** Those a task has no room for. */
  wordsUnused?: string[];
  wordsMark?: string;
  wordsBad?: string;
}

/** `where` is missing if it cannot be filed. */
export interface Proposal { name: string; mark: string; kind: string; why: string; text: string; where?: string; page?: PageId }

/** Changes worked out but not written. */
export interface Offer {
  id: string;
  files: { path: string; where: string; title: string; op: "add" | "edit" | "delete"; lines: DiffLine[] }[];
}

export interface Chat { page: PageId; items: Item[]; busy: boolean; /** Why the last words got no full answer. */ error: string | null }

export type DraftRule = RuleForm & { on: boolean; /** What the user calls the app. */ appName?: string };
/** One memory or rule as the assistant wants it. */
export interface DraftChange {
  ref: string;
  /** The page in whose conversation it was made. */
  by: PageId;
  /** The entry's id, the rule's key or the page of the words; null for a new one. */
  key: string | null;
  kind: "entry" | "rule" | "words";
  op: "add" | "edit" | "delete";
  page: PageId;
  /** The page's name. */
  where: string;
  group: Entry["kind"] | "";
  title: string;
  /** Of an entry or words. */
  lines?: DiffLine[];
  /** Of a rule. */
  was?: DraftRule;
  now?: DraftRule;
}

export type MemoryEvent =
  /** The memory files are no longer what a page last read. */
  | { type: "memory.changed" }
  | ({ type: "memory.chat" } & Chat)
  | { type: "memory.draft"; changes: DraftChange[] };

/** Text the user has not saved. Kept over page changes and restarts. */
export type Draft = { page: PageId; /** Not just opened: something was typed. */ touched?: true } & (
  | { kind: "entry"; group: Entry["kind"]; title: string; body: string; /** Missing for a new one. */ was?: Pick<Entry, "id" | "path" | "text"> }
  | { kind: "rule"; form: RuleForm; /** What the rule was, to find it again. Missing for a new one. */ was?: string }
  | { kind: "words"; text: string; /** What they were. */ was: string }
  | { kind: "proposal"; text: string }
);

const touchedOnly = (all: Record<string, Draft>) => Object.fromEntries(Object.entries(all).filter(([, d]) => d.touched));
const KEEP = "memory.drafts";
function kept(): Record<string, Draft> {
  try {
    return touchedOnly(JSON.parse(localStorage.getItem(KEEP) ?? "{}"));
  } catch {
    return {};
  }
}

export const page = signal<PageId | null>(null);
export const overview = signal<Overview | null>(null);
export const data = signal<PageData | null>(null);
export const pending = signal<Proposal[] | null>(null);
export const failure = signal<string | null>(null);
export const drafts = signal(kept());
/** What restoring would change, by page, until the user decides. Kept while the user looks at other pages. */
export const reviews = signal<Record<PageId, Offer>>({});
const chats = signal<Record<PageId, Chat>>({});
export const chatOn = (at: PageId): Chat => chats.value[at] ?? { page: at, items: [], busy: false, error: null };
/** The page where the assistant is answering, the one shown first. */
export const answering = () => [chatOn(page.value!), ...Object.values(chats.value)].find((c) => c.busy)?.page;
export const changes = signal<DraftChange[]>([]);
export const chatOpen = signal(false);
export const notice = signal<{ text: string; bad?: boolean; to?: PageId } | null>(null);

onEvent((e) => {
  if (e.type === "memory.chat") chats.value = { ...chats.value, [e.page]: { page: e.page, items: e.items, busy: e.busy, error: e.error } };
  if (e.type === "memory.draft") changes.value = e.changes;
});

// Good news leaves by itself; what went wrong, or leads somewhere, stays until closed.
effect(() => {
  const n = notice.value;
  if (!n || n.bad || n.to) return;
  const timer = setTimeout(() => (notice.value = null), 5000);
  return () => clearTimeout(timer);
});
effect(() => localStorage.setItem(KEEP, JSON.stringify(drafts.value)));

export function setDraft(key: string, draft: Draft | null) {
  const { [key]: _, ...rest } = drafts.value;
  drafts.value = draft ? { ...rest, [key]: draft } : rest;
}

export function setReview(at: PageId, review: Offer | null) {
  const { [at]: _, ...rest } = reviews.value;
  reviews.value = review ? { ...rest, [at]: review } : rest;
}

export function select(to: PageId) {
  if (page.value !== to) {
    notice.value = null;
    drafts.value = touchedOnly(drafts.value);
  }
  page.value = to;
  void reload();
}

let latest = 0;

/** Reads what is shown now. A slower, older answer is dropped. */
export async function reload() {
  const mine = ++latest;
  try {
    const list = await request<Overview>("memory.list");
    if (mine !== latest) return;
    const at = page.value ?? (proposals.value > 0 ? "proposals" : list.apps[0] ? "app:" + list.apps[0].id : "prefs");
    const got = at === "proposals" ? await request<Proposal[]>("memory.proposals") : await request<PageData>("memory.open", { page: at });
    if (mine !== latest) return;
    overview.value = list;
    if (at === "proposals") pending.value = got as Proposal[];
    else data.value = got as PageData;
    page.value = at === "proposals" ? at : data.value!.page;
    failure.value = null;
  } catch (e) {
    if (mine === latest) failure.value = (e as Error).message;
  }
}

/** Changes files, then reads again. If nothing was written the user is told why, and it is false, or null if it could not be done. */
export async function change(type: string, args: object, conflict = t("memory.conflict.save")): Promise<{ path?: string; gone?: true } | false | null> {
  try {
    const done = await request<{ conflict?: true; path?: string; gone?: true }>(type, args);
    if (done.conflict) notice.value = { text: conflict, bad: true };
    else notice.value = null;
    await reload();
    return !done.conflict && done;
  } catch (e) {
    notice.value = { text: (e as Error).message, bad: true };
    return null;
  }
}

/** The entry a draft was made from, or what took its place in the file since; undefined if it is gone. */
export function entryOf(d: Extract<Draft, { kind: "entry" }>, entries: Entry[]): Entry | undefined {
  if (!d.was) return undefined;
  const exact = entries.find((e) => e.id === d.was!.id);
  if (exact) return exact;
  const same = entries.filter((e) => e.path === d.was!.path);
  return same.length === 1 ? same[0] : undefined;
}

export const draftsOn = (at: PageId) => Object.entries(drafts.value).filter(([, d]) => d.page === at);
