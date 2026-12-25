import { batch, signal } from "@preact/signals";
import { request, send, settings } from "../link";
import type { Command, Event, Page, Settings } from "../protocol";

// Pages that are hard to come by, each a click away: how the download of the speech model and an update look, whatever
// happens to them. They go on from there as they would.

type Voice = Omit<Extract<Command, { type: "dev.voice" }>, "type">;
type Update = Omit<Extract<Command, { type: "dev.update" }>, "type">;

interface Scene {
  title: string;
  /** What to look for or to try there. */
  about?: string;
  /** "hello" and "voice" are the pages before the first steps, "ideas" is the last one. */
  at: "hello" | "voice" | "ideas" | Settings["tour"];
  page?: Page;
  voice?: Voice;
  /** Once the page is there. */
  then?: Voice;
  update?: Update;
  play?: string;
  /** What the user would do. */
  act?: (toBar: (e: Event) => void) => void;
  /** They were told before what the bar asks only once. */
  asked?: true;
}

const none: Voice = { state: "missing" }, ready: Voice = { state: "ready" };
const some: Voice = { state: "downloading", got: 0.3 }, cut: Voice = { ...some, offline: true };
const paused: Voice = { state: "missing", got: 0.3 };
const room: Voice = { state: "failed", got: 0.3, full: true, problem: "room" };
const wrong: Voice = { state: "failed", problem: "wrong" };
const notify: Page = { tab: "settings", section: "notify" }, about: Page = { tab: "settings", section: "about" };
const hold = (toBar: (e: Event) => void) => {
  toBar({ type: "host.talk", on: true });
  setTimeout(() => toBar({ type: "host.talk", on: false }), 300);
};

export const scenes: { title: string; scenes: Scene[] }[] = [
  { title: "首次引导", scenes: [
    { title: "从头走一遍", at: "hello", voice: none, about: "像新用户那样一步步走。密钥那屏会跳过。双击 Ctrl、按住右 Ctrl 都能用。" },
    { title: "问要不要下载", at: "voice", voice: none, about: "可以试“更改位置”。选下载或不下载，都会接着往下走。" },
    { title: "盘里放不下", at: "voice", voice: { ...none, full: true }, about: "点“更改位置”换一个盘，就能下载了。" },
    { title: "选的文件夹里已有模型", at: "voice", voice: none, then: ready },
    { title: "双击 Ctrl 叫我（在下载）", at: "try", voice: some, about: "双击 Ctrl，接着是还在下载的那一屏。" },
    { title: "双击 Ctrl 叫我（不下载）", at: "try", voice: none, about: "双击 Ctrl，直接到打字那一步。" },
    { title: "还在下载", at: "hold", voice: some, about: "可以点“不等了，先打字”。" },
    { title: "下载时断网", at: "hold", voice: cut },
    { title: "下载暂停了", at: "hold", voice: paused },
    { title: "下载失败", at: "hold", voice: wrong, about: "点“重试”重新下载。" },
    { title: "快下完了", at: "hold", voice: { state: "downloading", got: 0.97 }, about: "几秒后检查文件，然后自动变成“按住说话”。" },
    { title: "最后一页（没下载）", at: "ideas", voice: none, about: "最下面多一句可以在设置里下载。" },
  ] },
  { title: "设置里的下载", scenes: [
    { title: "没下载", at: "off", page: notify, voice: none, about: "可以试着打开“一直听”，会提示先下载。" },
    { title: "正在下载", at: "off", page: notify, voice: some, about: "可以暂停、接着下载，或在下载途中更改位置。" },
    { title: "断网", at: "off", page: notify, voice: cut },
    { title: "已暂停", at: "off", page: notify, voice: paused },
    { title: "正在检查文件", at: "off", page: notify, voice: { state: "checking", got: 1 } },
    { title: "正在搬到新位置", at: "off", page: notify, voice: { state: "moving", got: 1 } },
    { title: "空间不够", at: "off", page: notify, voice: room, about: "点“更改位置”换一个盘，再接着下载。" },
    { title: "文件不对", at: "off", page: notify, voice: wrong },
    { title: "已下载", at: "off", page: notify, voice: ready, about: "可以试“更改位置”和“删除”。" },
    { title: "上次的位置找不到了", at: "off", page: notify, voice: { ...none, problem: "lost" } },
  ] },
  { title: "状态条", scenes: [
    { title: "第一次按住说话，没有模型", at: "off", voice: none, act: hold },
    { title: "以后再按住说话", at: "off", voice: none, asked: true, act: hold, about: "只在状态条里提一句，约 4 秒。" },
    { title: "点麦克风，没有模型", at: "off", voice: none, asked: true, about: "点状态条左边的麦克风，每次都会问。" },
    { title: "下载时按住说话", at: "off", voice: some, asked: true, act: hold, about: "提一句下到多少了，约 4 秒。" },
    { title: "语音可以用了", at: "off", voice: { state: "downloading", got: 0.99 }, about: "等几秒，下完后状态条提醒一次。" },
  ] },
  { title: "更新", scenes: [
    { title: "有新版本", at: "off", page: about, voice: ready, update: { state: "none" }, about: "点“更新”走一遍，途中可以取消。" },
    { title: "正在下载", at: "off", page: about, voice: ready, update: { state: "downloading", got: 0.2 } },
    { title: "下载失败", at: "off", page: about, voice: ready, update: { state: "downloading", got: 0.2, offline: true } },
    { title: "等任务做完再装", at: "off", page: about, voice: ready, update: { state: "downloading", got: 1 }, play: "done", about: "任务做完后开始倒数。" },
    { title: "倒数 10 秒", at: "off", page: about, voice: ready, update: { state: "downloading", got: 1 }, about: "这里和状态条上都能取消。" },
    { title: "正在安装", at: "off", page: about, voice: ready, update: { state: "installing", got: 1 } },
    { title: "已经更新", at: "off", voice: ready, update: { state: "done" }, about: "重新打开后，状态条说一句。" },
  ] },
];

export const scene = signal<Scene | null>(null);
/** Counts up to have the pages begin anew: they remember what the user did there. */
export const round = signal(0);
export const manager = signal<Page | null>(null);

const sleep = (ms: number) => new Promise((done) => setTimeout(done, ms));
const frame = (id: string) => document.querySelector<HTMLIFrameElement>(id)?.contentDocument;
let turn = 0;

/** Clicks on through a page until `there` can be seen. */
async function walk(there: string, on: string, mine: number) {
  for (let i = 0; i < 80 && mine === turn; i++) {
    const page = frame("#manager");
    if (page?.querySelector(there)) return;
    [...(page?.querySelectorAll<HTMLButtonElement>(on) ?? [])].at(-1)?.click();
    await sleep(100);
  }
}

export async function show(s: Scene, toBar: (e: Event) => void) {
  const mine = ++turn;
  scene.value = s;
  manager.value = null;
  send({ type: "stop" });
  send({ type: "conversation.new" });
  send({ type: "dev.voice", ...(s.voice ?? ready) });
  send({ type: "dev.update", ...(s.update ?? { state: "none" }) });
  const before = s.at === "hello" || s.at === "voice";
  const hints = ["confirm", "away", "files", "jobs", "talk", "stay", ...(s.asked ? ["voice"] : [])];
  await request("settings.set", { patch: { welcomed: !before, tour: "off", hints, mic: { enabled: false } } });
  if (s.page === about && settings.peek()!.updates) await request("updates.check", {}).catch(() => undefined);
  if (mine !== turn) return;
  batch(() => {
    round.value++;
    manager.value = s.page ?? (before ? { tab: "history" } : null);
  });
  if (!before && s.at !== "off") {
    // Only now: a bar that comes up in the middle of the first steps ends them.
    for (let i = 0; i < 50 && !frame("#bar")?.querySelector("textarea"); i++) await sleep(100);
    await sleep(300);
    if (mine !== turn) return;
    await request("settings.set", { patch: { tour: s.at === "ideas" ? "do" : s.at } });
  }
  if (s.at === "voice") await walk(".voice", ".next", mine);
  if (s.at === "ideas") await walk(".ideas", ".choices .button, .next", mine);
  if (s.then && mine === turn) send({ type: "dev.voice", ...s.then });
  if (!s.act && !s.play) return;
  await sleep(1200);   // for the bar to be there
  if (mine !== turn) return;
  if (s.play) send({ type: "dev.play", name: s.play });
  s.act?.(toBar);
}
