import { signal } from "@preact/signals";
import type { Command, Confirm, Conversation, Event, Job, Mic, Reply, Requests, Run, Settings, Status, Update, Updates, VoiceModel } from "./protocol";
import { language, t } from "./text";

// The page's end of the connection to the core, and the latest of everything the core said.

export const status = signal<Status>({ phase: "idle" });
export const mic = signal<Mic>({ state: "off" });
export const confirms = signal<Confirm[]>([]);
/** How many of this row of confirmations were answered already. */
export const decided = signal(0);
export const runs = signal<Run[]>([]);
export const jobs = signal<Job[]>([]);
export const conversation = signal<Conversation | null>(null);
export const settings = signal<Settings | null>(null);
export const updates = signal<Updates | null>(null);
/** null where the core does not say: it has the model, and cannot update by itself. */
export const voiceModel = signal<VoiceModel | null>(null);
export const update = signal<Update | null>(null);
export const proposals = signal(0);
export const hotkeyProblem = signal<string | null>(null);
export const holdProblem = signal<string | null>(null);
/** False until the core answered, and while it is away. */
export const connected = signal(false);

interface WebView {
  postMessage(message: unknown): void;
  addEventListener(type: "message", listener: (e: { data: unknown }) => void): void;
}
const webview = (window as { chrome?: { webview?: WebView } }).chrome?.webview;

const listeners = new Set<(e: Event) => void>();
const waiting = new Map<number, { done: (data: unknown) => void; fail: (error: Error) => void }>();
let post: (message: object) => void;
let lastId = 0;

/** For events that are not kept here. Returns the way to stop. */
export function onEvent(listener: (e: Event) => void) {
  listeners.add(listener);
  return () => void listeners.delete(listener);
}

export function send(command: Command) {
  post(command);
}

/** Sends a request and waits for its reply; an error of the core's is thrown with its text. */
export function request<K extends keyof Requests>(type: K, args: Requests[K][0]): Promise<Requests[K][1]>;
export function request<T>(type: string, args?: object): Promise<T>;
export function request(type: string, args: object = {}): Promise<unknown> {
  const req = ++lastId;
  return new Promise((done, fail) => {
    waiting.set(req, { done, fail });
    post({ ...args, type, req });
  });
}

function receive(message: Event | Reply) {
  connected.value = true;
  switch (message.type) {
    case "reply": {
      const w = waiting.get(message.req);
      waiting.delete(message.req);
      if (message.error !== undefined) w?.fail(new Error(message.error));
      else w?.done(message.data);
      return;
    }
    case "status": status.value = message.status; break;
    case "mic": mic.value = message.mic; break;
    case "confirms":
      confirms.value = message.confirms;
      decided.value = message.done ?? 0;
      break;
    case "runs": runs.value = message.runs; break;
    case "jobs": jobs.value = message.jobs; break;
    case "conversation": conversation.value = message.conversation; break;
    case "item": {
      const c = conversation.value;
      if (!c) break;
      const at = c.items.findIndex((i) => i.id === message.item.id);
      const items = at < 0 ? [...c.items, message.item] : c.items.with(at, message.item);
      conversation.value = { ...c, items };
      break;
    }
    case "settings":
      language.value = message.language;
      settings.value = message.settings;
      break;
    case "updates": updates.value = message.updates; break;
    case "voiceModel": voiceModel.value = message; break;
    case "update": update.value = message; break;
    case "host.hotkey":
      hotkeyProblem.value = message.problem;
      holdProblem.value = message.hold;
      break;
    case "proposals": proposals.value = message.count; break;
  }
  listeners.forEach((l) => l(message));
}

if (webview) {
  post = (m) => webview.postMessage(m);
  webview.addEventListener("message", (e) => receive(e.data as Event | Reply));
  post({ type: "hello" });
} else {
  let socket: WebSocket;
  let queue: object[] = [];
  post = (m) => {
    // dev.html frames the pages and plays the shell.
    if ("type" in m && String(m.type).startsWith("host.") && !("req" in m)) parent.postMessage(m, location.origin);
    else if (socket.readyState === WebSocket.OPEN) socket.send(JSON.stringify(m));
    else queue.push(m);
  };
  window.addEventListener("message", (e) => {
    if (e.source === parent && parent !== window && e.origin === location.origin) receive(e.data as Event);
  });
  const connect = () => {
    socket = new WebSocket(`ws://${location.host}/ws`);
    socket.onopen = () => {
      post({ type: "hello" });
      const held = queue;
      queue = [];
      held.forEach(post);
    };
    socket.onmessage = (e) => receive(JSON.parse(e.data as string));
    socket.onclose = () => {
      connected.value = false;
      waiting.forEach((w) => w.fail(new Error(t("common.disconnected"))));
      waiting.clear();
      setTimeout(connect, 1000);
    };
  };
  connect();
}
