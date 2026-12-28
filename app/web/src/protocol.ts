// The messages between the core and the interface. The interface only shows what it is told and sends back what the
// user did; every permission check stays in the core. Plain JSON over WebView2's web messages, or over a WebSocket
// when a page is opened in a browser during development.
//
//   core -> page   an Event, sent to every page and to the shell. A page that connects first gets the current ones.
//   page -> core   a Command: { type, ... }. With a `req` number it is a request and gets one Reply.
//
// Sections with their own prefix ("memory.", "history.", "settings.") are described beside the code that uses them.

import type { MemoryEvent } from "./memory/data";
import type { Language } from "./text/language";

/** What the assistant is doing, sent whole on every change. */
export interface Status {
  phase: Phase;
  /** What the user asked for, in their words. */
  task?: string;
  step?: { index: number; total: number; title?: string };
  /** The current action, worded locally: 点击“C4”. */
  action?: string;
  target?: { title: string; app: string };
  /** Output tokens per second over the last few requests, not counting the wait for the first token. */
  tps?: number;
  /** Epoch milliseconds. `endedAt` is set once the task is over. */
  startedAt?: number;
  endedAt?: number;
  /** Of all requests of this task. `cachedOf` is the input of those that told how much was `cached`. */
  tokens?: { input: number; output: number; cached?: number; cachedOf?: number };
  /** The model's own running commentary. Hidden unless the user turns it on. */
  say?: string;
  /** A passing remark: 开始操作“预算.xlsx”. */
  notice?: string;
  /** An answer that belongs to no place on screen. Markdown, where [name](C:/folder/name.docx) is a link to a file. */
  reply?: string;
  /** The model is still writing `reply`, which is sent anew as it grows. */
  writing?: true;
  /** Set while phase is "paused". */
  pause?: {
    why: PauseReason;
    /** For "away": what it needs. */
    app?: string;
    /** For "unclear": when it goes on by itself, in epoch milliseconds. Left out while someone is talking again. */
    until?: number;
  };
  /** Set while phase is "asking". */
  question?: { text: string; options?: string[] };
  /** Set while phase is "error". The task is kept; `retry` goes on with it. */
  error?: { kind: "network" | "key" | "quota" | "other"; text: string; canRetry: boolean };
  /** What the user said while a Confirm was open. Taken up once that is answered; words never answer it. */
  held?: string;
  /** How it ended, set while phase is "done". */
  outcome?: "ok" | "stopped" | "failed";
  /** It only waits for a Job, so another conversation may be opened meanwhile. That ends the task, and the job goes on. */
  waiting?: true;
  /** It waits for a change on the screen, which may be for the user to make, or for their answer to Windows. Marks stay meanwhile. */
  guiding?: true;
}

export type Phase = "idle" | "working" | "paused" | "asking" | "done" | "error";

/**
 * touched  the user used the mouse or keyboard elsewhere; goes on by itself if nothing changed
 * changed  the user changed something; waits for "继续" or a new instruction
 * unclear  someone clearly spoke but nothing could be made out; goes on by itself after 4 s, or once the user says 继续
 * typing   the user is in our input box, or left a draft there
 * away     the next step needs a window, and the user is in another one; goes on once they are back, speak or `resume`
 */
export type PauseReason = "touched" | "changed" | "unclear" | "typing" | "away";

export interface Mic {
  /**
   * off          not always on; holding to talk still works
   * failed       always on, but the microphone or the recognizer broke down and nobody is listening
   * automuted    always on, but what is said now is left out: another program records, or the user writes in our input box
   * talking      the user holds the key, the box or the microphone button
   * recognizing  what was said is being turned into text
   */
  state: "off" | "failed" | "automuted" | "listening" | "hearing" | "talking" | "recognizing";
  /** While "automuted": the program that records, by the name the user knows it by: 微信输入法. */
  by?: string;
  /** While "failed": it tries again by itself. */
  retrying?: boolean;
  /** While "listening": nothing but silence comes, as from a microphone that is muted. */
  silent?: boolean;
  /** Beside "failed", "silent" or "unclear": Windows lets no desktop program use the microphone. */
  denied?: boolean;
  /** While "hearing": what was made out so far. More of it, or the words themselves, take its place. */
  draft?: string;
  /** The last words recognized. */
  heard?: string;
  /** Those words were not meant for the assistant. */
  ignored?: boolean;
  /** No model could be asked whether these words were meant for the assistant, so nothing was done about them. */
  unjudged?: string;
  /** Someone spoke but nothing could be made out. Not where that pauses a task: the pause says so itself.
   *  "cut": while listening, it would have been a yes, but its start was not recorded, so it may have been a no. */
  unclear?: boolean | "cut";
}

/** Something only the user may allow. Answered with the mouse, or by saying or sending just what stands on a button;
 *  never times out. */
export interface Confirm {
  id: string;
  kind: "action" | "memory" | "rule" | "trust";
  /** What is about to happen: 发送这封邮件？ */
  title: string;
  /** What it happens to: 收件人 张伟 · 主题 季度预算. */
  object: string;
  /** More to look at before deciding. Markdown. */
  detail?: string;
  /** Why the user is asked. The object then says all that matters, and the detail is folded away. */
  why?: string;
  /** For changes to files. */
  diff?: DiffLine[];
  yes: string;
  /** A third button, for a yes that goes further: 本对话不再问. */
  also?: string;
  no: string;
  /** The one on the page of permissions that would save the user this question. */
  setting?: "actions" | "messages" | "commands";
  /** The model is still writing it. Shown to be read along, and not to be answered yet; it may go away again. */
  draft?: boolean;
}

/** A command that goes on in the background, also after its task. */
export interface Run { id: string; command: string; startedAt: number; /** It changes nothing. */ reads: boolean }

/** Something done in the background for a conversation. It goes on when the user opens another. */
export interface Job {
  /** "a1" is only unique within its conversation. "main" is the task itself, and only ever "left". */
  id: string;
  conversation: string;
  /** The title of its conversation, where that is not the open one. */
  from?: string;
  /** 改端口配置 */
  title: string;
  /**
   * asking  waits for an answer. Without a `question` there is nothing for the user to answer yet.
   * left    was not done when the app was closed or broke down, and goes on only if the user wants it to
   * offer   done, and asks whether to go on with `then`, which takes the mouse and the keyboard
   */
  state: "working" | "queued" | "asking" | "left" | "offer";
  /** 正在改 config.ini */
  action?: string;
  question?: string;
  /** 重启软件看效果 */
  then?: string;
  startedAt: number;
}

/** A file that was changed, of which the former content is kept. The id is unique within the conversation. */
export interface FileChange { id: string; path: string; op: "changed" | "new" | "deleted"; state: "changed" | "restored" }

export interface DiffLine { op: "same" | "add" | "del"; text: string }

/** One entry of a conversation. Consecutive steps are folded when shown. */
export type Item = { id: string; at: number } & (
  | { kind: "user"; text: string; voice?: boolean }
  | { kind: "reply"; text: string; /** It was shown as a mark beside its target. */ marked?: boolean }
  | { kind: "step"; text: string; ok: boolean; app?: string }
  | { kind: "question"; text: string; options?: string[] }
  | { kind: "confirm"; text: string; yes: boolean }
  | { kind: "notice"; text: string }
  /** What came of a job, or the files the task itself changed. */
  | { kind: "result"; text?: string; job?: string; files?: FileChange[] }
);

export interface Conversation {
  id: string;
  title: string;
  /** Where files go when neither the user nor the context says. */
  workspace?: string;
  pinned?: boolean;
  updatedAt: number;
  items: Item[];
}

export interface Settings {
  /** Of the interface. "system" goes by Windows. */
  language: "system" | Language;
  bar: {
    show: Record<BarField, boolean>;
    theme: "system" | "light" | "dark";
    /** 0.85 to 1.3 */
    scale: number;
    /** 0.8 to 1, background only: below that grey text is lost on a white window. */
    opacity: number;
    /** Set when the user picked a colour of their own. */
    colors: Partial<Record<Exclude<Phase, "idle">, string>>;
    position: BarPosition;
  };
  hotkey: { kind: "double"; key: "Ctrl" | "Alt" | "Shift" } | { kind: "combo"; keys: string };
  notify: { done: boolean; needed: boolean };
  mic: {
    /** Always on. */
    enabled: boolean;
    /** It was on before, so the user has read what that means. */
    known: boolean;
    /** What to hold to talk. */
    hold: HoldKey;
  };
  /** The keys themselves never reach a page. */
  model: {
    /** Whether the one in use can be used. */
    hasKey: boolean;
    /** The id of the one in use. */
    key: string | null;
    keys: MainModel[];
    /** The one of `quicks` in use, for small jobs such as titles; the main model does them when null. */
    quick: QuickModel | null;
    quicks: QuickModel[];
  };
  /** Whether the marks on the screen go away by themselves once there was time to read them. */
  marks: { fade: boolean };
  /** Whether our windows are left out of screenshots, recordings and shared screens. */
  capture: { hidden: boolean };
  trustedDirs: string[];
  /** Whether commands are reviewed, so that only the doubtful ones are asked about, or each is asked about. */
  commands: "auto" | "ask";
  /** The same for messages to others. */
  messages: "auto" | "ask";
  /** Whether to look for a new version once a day. */
  updates: { auto: boolean };
  /** Which of the two real cores runs, from the next start on. Only to be changed in settings.json. */
  core: "python" | "csharp";
  /** False until the first-run page is finished. */
  welcomed: boolean;
  /** The first steps, with a real task as the example.
   *  try     the manager's window asks the user to call the assistant
   *  hold    it came, and they try to hold a key and talk; what they say is only shown
   *  listen  the same with having it always listen, if they like
   *  say     an example is in the box, to be sent
   *  do      it works on the example, or has just done it */
  tour: "off" | "try" | "hold" | "listen" | "say" | "do";
  /** What the user was told on meeting it for the first time, see bar/hints.ts. */
  hints: string[];
}

/** `label` is the name the user gave it, which no other in its list has. */
export interface SavedKey { id: string; label: string; hasKey: boolean }
/** `context` is how many tokens it takes, null when the user did not say. */
export interface MainModel extends SavedKey { name: string; url: string; context: number | null }
/** An empty `url` is the main model's address, with the main key. */
export interface QuickModel extends SavedKey { name: string; url: string }

/** This version, and what is known of a newer one. */
export interface Updates {
  version: string;
  /** Such as "Windows 11 26300". */
  system: string;
  /** "owner/name" on GitHub. */
  repo: string;
  /** The last time a check worked. */
  checkedAt: number | null;
  /** Only when it is newer than this one. The notes are Markdown. */
  latest: { version: string; notes: string; size?: number | null } | null;
  /** This program can be replaced by the newer one; else there is only the page to download it from. */
  installs?: boolean;
}

/** The model that understands speech, 700 MB the user may do without.
 *  missing      not there, or only `got` of it where the user paused; `problem` where it was there once
 *  downloading  with a `problem` while the network is away: it goes on by itself
 *  moving       to another folder: `got` and `total` are of what is moved
 *  failed       and does not go on by itself */
export interface VoiceModel {
  state: "missing" | "downloading" | "checking" | "moving" | "ready" | "failed";
  got: number;
  total: number;
  /** Why it does not go on, for the user to read. */
  problem?: string;
  /** Where its files are, or will be. */
  folder?: string;
  /** What is left on that disk, null if that is not known. */
  free?: number | null;
  /** The folder is one of the user's own: its files are never deleted. */
  theirs?: boolean;
}

/** A newer version on its way in, as the user asked for.
 *  waiting   it is there, and waits for what the `problem` says, such as the task
 *  counting  it is installed at `until`, unless the user cancels
 *  done      this is the first time the program runs after it */
export interface Update {
  state: "none" | "downloading" | "checking" | "waiting" | "counting" | "installing" | "failed" | "done";
  got: number;
  total: number;
  problem?: string;
  until?: number;
}

/** "key" is the right Ctrl key by itself, or the second press where a double tap calls the bar. */
export type HoldKey = { kind: "key" } | { kind: "combo"; keys: string } | { kind: "off" };

export type BarField = "step" | "action" | "target" | "tps" | "elapsed" | "tokens" | "say";

/** Where the bar sits in the work area. `custom` is left by dragging: its centre and nearest edge, 0 to 1. */
export type BarPosition =
  | { at: "top-left" | "top" | "top-right" | "bottom-left" | "bottom" | "bottom-right" }
  | { at: "custom"; x: number; y: number };

/** Drawn by the shell, not by a page. Rectangles are screen pixels: [left, top, right, bottom]. */
export interface Mark {
  id: string;
  text?: string;
  /** What it points at. Without it the mark is text only, placed by `at`. */
  rect?: Rect;
  /** Several candidates, numbered from 1. */
  boxes?: Rect[];
  shape?: "box" | "ellipse" | "underline" | "arrow";
  /** For text only, or to move the text away from its usual place: the text's top left corner. */
  at?: [number, number];
  color?: string;
  background?: string;
  /**
   * The model is still writing `text`. The mark is sent anew under the same id as it grows, and once without this when
   * it is whole; the bubble then grows in its place. Taken back by `mark.clear` if nothing comes of it.
   */
  draft?: boolean;
}
export type Rect = [number, number, number, number];

/** The model managing this app itself: it cannot see our windows, so it cannot click them. */
export interface PanelAction {
  do: "collapse" | "expand" | "move" | "open";
  position?: BarPosition;
  page?: Page;
}
/** `app` picks an app on the memory page, `conversation` one of the past ones. "proposals" is the memory page at what waits for a decision, "key" the
 *  settings at the model key. `section` is a page of the settings. */
export interface Page { tab: "history" | "memory" | "proposals" | "skills" | "settings" | "key"; app?: string; conversation?: string; section?: Section; /** On the page of permissions. */ at?: Confirm["setting"] }
export type Section = "permissions" | "bar" | "hotkey" | "notify" | "key" | "usage" | "privacy" | "about";

export type Event =
  | { type: "status"; status: Status }
  | { type: "mic"; mic: Mic }
  /** How loud it is while the user holds to talk, 0 to 1, some ten times a second. */
  | { type: "mic.level"; level: number }
  /** What was said while holding. It goes into the input box, for the user to correct and send. */
  | { type: "mic.text"; text: string }
  /** What was heard was meant for the assistant and is being done. The input box closes if there is nothing in it. */
  | { type: "mic.taken" }
  /** Oldest first; only the first is shown. */
  /** All that are open; the first is the one to answer. done: how many were answered since the last time none was. */
  | { type: "confirms"; confirms: Confirm[]; done?: number }
  /** All that run in the background. */
  | { type: "runs"; runs: Run[] }
  /** All of them, of every conversation. */
  | { type: "jobs"; jobs: Job[] }
  /** Files of a conversation were put back, or changed again. For the open one its entries come as well, as "item". */
  | { type: "files"; conversation: string; files: FileChange[] }
  | { type: "conversation"; conversation: Conversation }
  /** Added to, or changed in, the open conversation. */
  | { type: "item"; item: Item }
  /** With the language in use, which the setting may leave to Windows. */
  | { type: "settings"; settings: Settings; language: Language }
  | { type: "updates"; updates: Updates }
  | ({ type: "voiceModel" } & VoiceModel)
  | ({ type: "update" } & Update)
  /** Memories waiting for the user's decision. */
  | { type: "proposals"; count: number }
  | MemoryEvent
  | { type: "panel"; panel: PanelAction }
  /** For the shell. Without an id every mark goes. */
  | { type: "mark"; mark: Mark }
  | { type: "mark.clear"; id?: string }
  | { type: "toast"; title: string; text: string }
  /** From the shell: the user called for the bar. With `toggle` by the hotkey, which also puts it away. */
  | { type: "host.input"; toggle?: true }
  /** From the shell: the key to talk was pressed or let go. */
  /** waited: the key has been held long enough to be no slip. The manager window only hears of it while it shows the first
   *  steps, when the key was let go too soon to count. */
  | { type: "host.talk"; on: boolean; cancel?: boolean; waited?: boolean }
  /** From the shell: the keyboard could not be had, so nothing typed would arrive. */
  | { type: "host.unfocused" }
  /** From the shell: the user pressed a mouse button somewhere else while the bar is on screen. */
  | { type: "host.outside" }
  /** From the shell: which way there is room for the panel, and which part of the page's width is on the screen. */
  | { type: "host.side"; opens: "down" | "up"; maxHeight: number; from: number; to: number }
  /** From the shell: why the hotkey, or the key to talk, does not work; null when it does. */
  | { type: "host.hotkey"; problem: string | null; hold: string | null }
  /** From the shell, to the manager window only. */
  | { type: "host.page"; page: Page };

export type Command =
  /** A new task, an answer, or a word in the middle of a task; the core knows which. */
  | { type: "say"; text: string }
  | { type: "stop" }
  | { type: "resume" }
  | { type: "retry" }
  | { type: "confirm"; id: string; yes: boolean; also?: true }
  /** Ends a command in the background. It gets a few seconds to stop by itself. */
  | { type: "run.end"; id: string }
  | { type: "job.answer"; conversation: string; id: string; text: string }
  /** Also for one that was left, and is not wanted any more. */
  | { type: "job.stop"; conversation: string; id: string }
  /** Goes on with one that was left. In another conversation it opens that one first. */
  | { type: "job.resume"; conversation: string; id: string }
  /** Answers an offer. A yes in another conversation opens that one first. */
  | { type: "job.go"; conversation: string; id: string; yes: boolean }
  /** The input box of the bar. `text`: there is anything in it, be it a space or a word still in the input method. */
  | { type: "input"; focused: boolean; text: boolean }
  /** Works where the open one does, unless told where; null is nowhere. The reply is its id. */
  | { type: "conversation.new"; workspace?: string | null }
  | { type: "conversation.open"; id: string }
  /** Applies to the open conversation. Choosing a folder also trusts it. */
  | { type: "workspace"; path: string | null }
  /** Listen although another program records, for as long as that one does. */
  | { type: "mic.anyway" }
  /** Try to listen again after it failed. */
  | { type: "mic.restart" }
  /** The user may be about to hold to talk: what is said from now on is kept until that is known. */
  | { type: "mic.near"; on: boolean }
  /** Holding to talk starts and ends. What was said is thrown away with `cancel`. */
  | { type: "mic.talk"; on: boolean; cancel?: boolean }
  /** Begins, goes on, or tries again. */
  | { type: "voiceModel.download" }
  /** Stops, and keeps what is there. */
  | { type: "voiceModel.cancel" }
  /** Downloads the newer version and installs it, or tries again. */
  | { type: "update.install" }
  /** Until it is being installed. */
  | { type: "update.cancel" }
  | { type: "mark.closed"; id: string }
  // Handled by the shell; the development server ignores them.
  /** The part of the bar page the window should show, how wide the page has to be, and where in it the small bar has its
   *  middle, which is what a position is about. In CSS pixels. */
  | { type: "host.size"; left: number; width: number; height: number; widest: number; middle: number }
  | { type: "host.drag" }
  /** true: activate the bar so it can take typing. false: give the focus back to where it was. */
  | { type: "host.focus"; on: boolean }
  | { type: "host.hide" }
  /** Brings the bar up with its input box open. */
  | { type: "host.bar" }
  | { type: "host.manager"; page: Page }
  | { type: "host.close" }
  // Only the stand-in core knows these.
  | { type: "dev.play"; name: string }
  | { type: "dev.voice"; state: VoiceModel["state"]; got?: number; offline?: boolean; full?: boolean; problem?: "lost" | "room" | "wrong" }
  | { type: "dev.update"; state: Update["state"]; got?: number; offline?: boolean };

export interface Reply { type: "reply"; req: number; data?: unknown; error?: string }

/** Requests every page may use; the rest are described beside their users. */
export interface Requests {
  /** null when the user cancelled. */
  "host.pick-folder": [{}, string | null];
  /** An app's icon by its process name, as a data: URL; null if there is none to be found. */
  "host.app-icon": [{ app: string }, string | null];
  /** Whether Windows opens the program as the user signs in, after changing that with `on`. "blocked": the user turned it off in Windows,
   *  whose page for that `windows` opens. null if the program is not installed. */
  "host.startup": [{ on?: boolean; windows?: true }, "on" | "off" | "blocked" | null];
  /** Opens an address in the browser or the mail program. Only GitHub and the author's mail are allowed. */
  "host.open": [{ url: string }, null];
  /** Opens a file or folder with its usual program. What could run is only shown in its folder. An error says why it did not. */
  "host.open-file": [{ path: string }, null];
  /** Puts up what else can be done with it at a point of the page, in physical pixels. The reply comes once that is over. */
  "host.file-menu": [{ path: string; workspace?: string; x: number; y: number }, null];
  /** Looks for a newer version now. What it finds comes as "updates"; an error says why it could not. */
  "updates.check": [{}, null];
  /** Has the model that understands speech in this folder. If it is there already it is taken as it is; else whatever there
   *  is of it moves. */
  "voiceModel.place": [{ folder: string }, null];
  /** Turns the microphone off too. */
  "voiceModel.delete": [{}, null];
  /** What was changed, or with `since` what the user changed after that. */
  "file.diff": [{ conversation: string; id: string; since?: boolean }, DiffLine[]];
  /** Puts back what was there before. `touched`: the user changed it since, so nothing was done; `force` does it anyway. */
  "file.restore": [{ conversation: string; id: string; force?: boolean }, { state: FileChange["state"]; touched: boolean }];
  /** Takes that back. */
  "file.redo": [{ conversation: string; id: string }, { state: FileChange["state"]; touched: boolean }];
  "dev.list": [{}, { name: string; title: string; about: string }[]];
}
