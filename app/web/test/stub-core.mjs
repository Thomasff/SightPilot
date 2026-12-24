// A stand-in for experiments\host\host.py, for real-core.test.mjs: the same messages, no desktop and no model. What it
// does depends on the words. "echo" tells the last message of a type it was sent.
import { createInterface } from "node:readline";

const tell = (m) => process.stdout.write(JSON.stringify(m) + "\n");
const got = {};
let n = 0;
let status = { phase: "idle" };
const patch = (change) => tell({ type: "status", status: (status = JSON.parse(JSON.stringify({ ...status, ...change }))) });
const item = (i) => tell({ type: "item", item: { ...i, id: `i${process.pid}-${++n}`, at: Date.now() } });
const end = (outcome) => patch({ phase: "done", outcome, endedAt: Date.now(), action: undefined, question: undefined });
let jobs = [];
const showJobs = (now) => tell({ type: "jobs", jobs: (jobs = now) });
const answer = (m, more) => tell({ type: "answer", req: m.req, ...more });
const FILES = [
  { id: "f1", path: "E:\\演示\\a.ini", op: "changed", state: "changed" },
  { id: "f2", path: "E:\\演示\\b.ini", op: "new", state: "changed" },   // which the user changed since
];
const usage = (more) => tell({
  type: "usage.record",
  record: { at: Date.now(), task: "t1", conversation: got.conversation.id, purpose: "fast", host: "api.deepseek.com", model: "deepseek-flash",
    input: 100, cached: 60, output: 5, reasoning: null, images: 0, firstMs: 1, ms: 2, result: "ok", error: null, ...more },
});

tell({ type: "ready" });
// What came, in its order, for "told".
const order = [];
createInterface({ input: process.stdin }).on("line", (line) => {
  const m = JSON.parse(line);
  if (m.type === "conversation" && status.waiting) {
    // It ends by itself, and what it still tells comes too late.
    const late = got.conversation.id;
    status = { phase: "idle" };
    tell({ type: "status", conversation: late, status: { phase: "done", outcome: "stopped", task: "late" } });
  }
  got[m.type] = m;
  if (m.type !== "say") order.push([m.type, m.id ?? m.conversation]);
  if (m.type.startsWith("file.")) {
    if (m.id === "die") process.exit(3);
    const f = FILES.find((x) => x.id === m.id);
    if (!f) return void answer(m, { error: "没有这个文件的记录" });
    // Not answered in the order they were asked, to see that answers find their way.
    if (m.type === "file.diff") return void setTimeout(answer, m.since ? 0 : 300, m, { data: [{ op: "same", text: m.since ? "since" : m.id }] });
    const touched = m.type === "file.restore" && f.id === "f2" && !m.force;
    const state = touched || m.type === "file.redo" ? "changed" : "restored";
    if (!touched) tell({ type: "files", conversation: m.conversation, files: [{ ...f, state }] });
    answer(m, { data: { state, touched } });
  }
  if (m.type === "job.close") {
    showJobs(jobs.filter((j) => j.conversation !== m.conversation));
    answer(m, {});
  }
  if (m.type === "job.stop") showJobs(jobs.filter((j) => j.id !== m.id));
  if (m.type === "setup") tell({ type: "mic", mic: { state: m.mic.enabled ? "listening" : "off" } });
  if (m.type === "mic.talk") tell(m.on ? { type: "mic", mic: { state: "talking" } } : { type: "mic.text", text: "说的话" });
  if (m.type === "run.end") {
    tell({ type: "runs", runs: [] });
    tell({ type: "item", conversation: got.first, item: { kind: "notice", text: `结束了 ${m.id}`, id: `i${process.pid}-${++n}`, at: Date.now() } });
  }
  if (m.type === "stop" && status.phase !== "idle") end("stopped");
  if (m.type === "confirm") {
    tell({ type: "confirms", confirms: [] });
    item({ kind: "confirm", text: "删除？", yes: m.yes });
    end("ok");
  }
  if (m.type !== "say") return;
  item({ kind: "user", text: m.text });
  status = {};
  patch({ phase: "working", task: m.text, startedAt: Date.now() + n, tokens: { input: 0, output: 0 } });
  const [what, about] = m.text.split(" ");
  if (what === "die") process.exit(3);
  if (what === "garbage") process.stdout.write("not json\n");
  if (what === "wait") return;
  if (what === "run") {
    got.first = got.conversation.id;
    tell({ type: "runs", runs: [{ id: "r1", command: "npm test", startedAt: Date.now(), reads: false }] });
  }
  if (what === "trust") tell({ type: "trust", path: about });
  if (what === "told") item({ kind: "reply", text: JSON.stringify(order) });
  if (what === "job" || what === "await") {
    showJobs([...jobs, { id: `a${++n}`, conversation: got.conversation.id, title: "改端口", state: "working", action: "正在改 a.ini", startedAt: Date.now() }]);
    if (what === "await") return void patch({ waiting: true });
    item({ kind: "result", job: "a1", files: FILES });
  }
  if (what === "delete") return void tell({ type: "confirms", done: 1, confirms: [{ id: "c1", kind: "action", title: "删除？", object: "", yes: "同意", no: "不同意" }] });
  if (what === "echo") item({ kind: "reply", text: JSON.stringify(got[about] ?? null) });
  usage();
  usage({ input: null, cached: null, output: null, result: "cut" });
  end("ok");
}).on("close", () => process.exit(0));
