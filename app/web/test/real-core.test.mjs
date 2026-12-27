// Checks the side of the real core that is in C#: starting the process, passing messages, keeping the conversation and the
// usage. The process is stub-core.mjs; the last tests start the core itself and, where it is
// there, the one in Python before it, which do nothing without a key.
// Run: npm test   (build first: dotnet build app\src\Serve, app\src\Agent for the core in C# and app\src\AgentCheck for one that dies)
import assert from "node:assert/strict";
import { chmodSync, existsSync, mkdirSync, mkdtempSync, readdirSync, readFileSync, rmSync, symlinkSync, writeFileSync } from "node:fs";
import { rm } from "node:fs/promises";
import { createServer } from "node:http";
import { tmpdir } from "node:os";
import { basename, dirname, join } from "node:path";
import { describe, test } from "node:test";
import { fileURLToPath } from "node:url";
import { artifacts, serve } from "./port.mjs";

const here = dirname(fileURLToPath(import.meta.url));
const root = join(here, "../../..");
const STUB = [process.execPath, join(here, "stub-core.mjs")];

/** Answers every request for a title with the same one, so that nothing leaves this computer. */
const asked = [];
let refuse = 0;
const titles = createServer((request, response) => {
  let body = "";
  request.setEncoding("utf8").on("data", (d) => (body += d)).on("end", () => {
    if (body.includes("测试连接") && refuse) return void response.writeHead(refuse).end("sk-quick");
    asked.push(body);
    response.setHeader("Content-Type", "text/event-stream");
    response.end(`data: ${JSON.stringify({ choices: [{ delta: { content: "整理好的标题" }, finish_reason: "stop" }] })}\n\n`
      + `data: ${JSON.stringify({ choices: [], usage: { prompt_tokens: 7, completion_tokens: 3 } })}\n\ndata: [DONE]\n\n`);
  });
});
await new Promise((done) => titles.listen(0, "127.0.0.1", done));
titles.unref();

async function app(t, { core = STUB, key = "sk-test", before = () => {}, env = {} } = {}) {
  const home = mkdtempSync(join(tmpdir(), "sightpilot-"));
  before(home);
  const { child, port, log } = await serve(["--home", home, "--core", ...core], { env: { ...process.env, ...env } });
  const c = { home, items: [], confirms: [], log: log() };
  child.stderr.on("data", (d) => (c.log += d));
  const socket = new WebSocket(`ws://localhost:${port}/ws`, { headers: { Origin: "http://localhost" } });
  await new Promise((done, fail) => ((socket.onopen = done), (socket.onerror = fail)));
  const checks = new Set();
  const replies = new Map();
  socket.onmessage = (e) => {
    const m = JSON.parse(e.data);
    if (m.type === "reply") return void replies.get(m.req)(m);
    if (m.type === "status") c.status = m.status;
    if (m.type === "mic") ((c.mic = m.mic), c.mics?.push(m.mic.state));
    if (m.type === "mic.text") c.text = m.text;
    if (m.type === "confirms") [c.confirms, c.decided] = [m.confirms, m.done];
    if (m.type === "runs") c.runs = m.runs;
    if (m.type === "jobs") c.jobs = m.jobs;
    if (m.type === "toast") (c.toasts ??= []).push(m.title);
    if (m.type === "files") (c.files ??= []).push(m);
    if (m.type === "conversation") ((c.conversation = m.conversation), (c.items = m.conversation.items));
    if (m.type === "item") {
      const at = c.items.findIndex((i) => i.id === m.item.id);
      if (at < 0) c.items.push(m.item);
      else c.items[at] = m.item;
    }
    checks.forEach((x) => x());
  };
  t.after(async () => {
    socket.close();
    child.kill();
    await new Promise((done) => child.once("exit", done));
    await rm(home, { recursive: true, force: true, maxRetries: 10, retryDelay: 200 });   // rmSync() does not try again while the core still ends
  });
  let req = 0;
  c.send = (m) => socket.send(JSON.stringify(m));
  c.ask = (m) => new Promise((done) => (replies.set(++req, done), c.send({ ...m, req })));
  c.until = (what, holds) => new Promise((done, fail) => {
    const timer = setTimeout(() => (checks.delete(check), fail(new Error(`waited for ${what}, got ${JSON.stringify(c.status)}\n${c.log}`))), 15000);
    const check = () => holds() && (clearTimeout(timer), checks.delete(check), done());
    checks.add(check);
    check();
  });
  c.phase = (p) => c.until(p, () => c.status?.phase === p);
  c.say = async (text, phase = "done") => {
    const before = c.status.startedAt;
    c.send({ type: "say", text });
    await c.until(`${text}: ${phase}`, () => c.status.startedAt !== before && c.status.phase === phase);
  };
  c.echo = async (type) => {
    await c.say(`echo ${type}`);
    return JSON.parse(c.items.at(-1).text);
  };
  c.send({ type: "hello" });
  await c.phase("idle");
  await c.ask({ type: "settings.quick", name: "small", url: `http://127.0.0.1:${titles.address().port}`, key: "sk-quick" });
  if (key) await c.ask({ type: "settings.key", key });
  return c;
}

describe("the real core", { concurrency: 4 }, () => {
  test("a task is passed on, and its entries are kept", async (t) => {
    const c = await app(t);
    await c.say("做点什么");
    assert.equal(c.status.outcome, "ok");
    await c.until("a title", () => c.conversation.title === "整理好的标题");
    const saved = JSON.parse(readFileSync(join(c.home, "history", c.conversation.id + ".json"), "utf8"));
    assert.deepEqual(saved.items, c.items);
    assert.equal(c.items[0].text, "做点什么");
  });

  test("the folder of the conversations is there before the first one", async (t) => {
    const c = await app(t);
    assert.deepEqual(readdirSync(join(c.home, "history")), []);
  });

  test("that it cannot be made stops nothing, and is told as when saving fails", async (t) => {
    const c = await app(t, { before: (home) => writeFileSync(join(home, "history"), "") });
    await c.say("做点什么");
    assert.equal(c.status.outcome, "ok");
    await c.until("the toast", () => c.toasts?.includes("对话没能保存"));
  });

  test("the connection to a saved model can be tried", async (t) => {
    const c = await app(t, { key: "" });
    const good = await c.ask({ type: "settings.test", quick: true });
    assert.ok(good.data.ms >= 0 && good.data.ms < 5000, JSON.stringify(good));
    assert.match((await c.ask({ type: "settings.test", quick: false })).error, /密钥/);
    refuse = 401;
    const bad = await c.ask({ type: "settings.test", quick: true });
    refuse = 0;
    assert.match(bad.error, /不接受这个密钥/);
    assert.ok(!bad.error.includes("sk-quick"));
    const day = new Date().toLocaleDateString("sv");
    const { purposes } = (await c.ask({ type: "usage.query", from: day, to: day })).data;
    assert.deepEqual(purposes.map((p) => [p.purpose, p.requests]), [["test", 2]]);
  });

  test("a main model of the user's is told of, and asked to point at something", async (t) => {
    const c = await app(t);
    let answer;
    const seen = [];
    const server = createServer((req, res) => {
      let body = "";
      req.setEncoding("utf8").on("data", (d) => (body += d)).on("end", () => {
        const b = JSON.parse(body);
        seen.push(b);
        const { status = 200, delta = { content: "好" } } = b.tools ? answer : {};
        res.writeHead(status, { "content-type": "text/event-stream" });
        res.end(status === 200 ? `data: ${JSON.stringify({ choices: [{ delta, finish_reason: "stop" }] })}\n\ndata: [DONE]\n\n` : "{}");
      });
    });
    await new Promise((done) => server.listen(0, "127.0.0.1", done));
    t.after(() => server.close());
    const url = `http://127.0.0.1:${server.address().port}/v1`;
    await c.ask({ type: "settings.key", name: "own", url, context: 64000, key: "sk-own" });
    const click = (args) => ({ delta: { tool_calls: [{ index: 0, id: "1", function: { name: "click", arguments: JSON.stringify(args) } }] } });
    for (const [a, sees, tools] of [
      [click({ x: 765, y: 410 }), "yes", true], [click({ x: 742, y: 729 }), "off", true], [{ delta: { content: "在 (760, 420)" } }, "yes", false],
      [{ delta: { content: "看不到图片" } }, "no", false], [{ status: 400 }, "no", false],
    ]) {
      answer = a;
      const { data, error } = await c.ask({ type: "settings.test", quick: false });
      assert.deepEqual([data?.sees, data?.tools, error], [sees, tools, undefined], JSON.stringify(a));
    }
    assert.ok(seen.every((b) => !("thinking" in b) && !("enable_thinking" in b) && !("max_tokens" in b)), "it may not know these");
    assert.deepEqual((await c.echo("setup")).model, { url, name: "own", key: "sk-own", context: 64000 });
    // an address that only passes requests on to DeepSeek
    seen.length = 0;
    answer = { delta: { content: "看不到图片" } };
    await c.ask({ type: "settings.key", name: "deepseek-flash", url, context: 64000, key: "sk-own" });
    await c.ask({ type: "settings.test", quick: false });
    assert.ok(seen.length > 0 && seen.every((b) => b.thinking?.type === "disabled" && b.max_tokens > 0 && b.temperature === 0), JSON.stringify(seen.map((b) => b.thinking)));
  });

  test("a service of the user's is asked through the proxy of the system, one on this computer is not", async (t) => {
    const seen = [];
    const proxy = createServer((req, res) => (seen.push(req.url), res.writeHead(502).end()));
    proxy.on("connect", (req, socket) => (seen.push(req.url + JSON.stringify(req.rawHeaders)), socket.on("error", () => {}).end("HTTP/1.1 502 X\r\nContent-Length: 0\r\n\r\n")));
    const near = createServer((req, res) => {
      res.writeHead(200, { "content-type": "text/event-stream" });
      res.end(`data: ${JSON.stringify({ choices: [{ delta: { content: "好" }, finish_reason: "stop" }] })}\n\n`);
    });
    for (const s of [proxy, near]) {
      await new Promise((done) => s.listen(0, "127.0.0.1", done));
      t.after(() => s.close());
    }
    const at = `http://127.0.0.1:${proxy.address().port}`;
    const c = await app(t, { env: { HTTPS_PROXY: at, HTTP_PROXY: at, NO_PROXY: "" } });
    await c.ask({ type: "settings.quick", name: "near", url: `http://127.0.0.1:${near.address().port}`, key: "sk-near" });
    const good = await c.ask({ type: "settings.test", quick: true });
    assert.ok(good.data?.ms >= 0, JSON.stringify(good));
    assert.deepEqual(seen, []);
    await c.ask({ type: "settings.key", name: "own", url: "https://model.invalid/v1", key: "sk-own" });
    assert.match((await c.ask({ type: "settings.test", quick: false })).error, /请检查网络或代理/);
    assert.ok(seen.length > 0 && seen.every((x) => x.startsWith("model.invalid:443") && !x.includes("sk-own")), seen.join());
  });

  test("a title is made once, and never in place of the user's", async (t) => {
    const c = await app(t);
    const about = (text) => asked.filter((x) => x.includes(text)).length;
    await c.say("第一件");
    await c.until("a title", () => c.conversation.title === "整理好的标题");
    await c.say("第二件");
    await c.ask({ type: "conversation.new" });
    await c.say("wait 第三件", "working");
    await c.ask({ type: "history.rename", id: c.conversation.id, title: "我的" });
    c.send({ type: "stop" });
    await c.phase("done");
    await new Promise((done) => setTimeout(done, 500));
    assert.deepEqual([about("第一件"), about("第二件"), about("第三件"), c.conversation.title], [1, 0, 0, "我的"]);
  });

  test("the assistant is told what each page is for, after what is the same on all of them", async (t) => {
    const c = await app(t, { key: "" });
    await c.ask({ type: "settings.key", name: "main", url: `http://127.0.0.1:${titles.address().port}`, key: "sk-main" });
    const [prefs, flows, proposals, excel, word] = await Promise.all(["prefs", "flows", "proposals", "app:excel", "app:winword"].map(async (page) => {
      const words = `这一页放什么 ${page} ${c.home.slice(-6)}`;
      await c.ask({ type: "memory.say", page, text: words });
      for (let n = 0; n < 100 && !asked.some((x) => x.includes(words)); n++) await new Promise((done) => setTimeout(done, 50));
      const { messages, tools } = JSON.parse(asked.find((x) => x.includes(words)));
      assert.equal(messages[0].role, "system");
      return { told: messages[0].content, tools };
    }));
    assert.equal(excel.told, word.told);
    const all = [prefs, flows, proposals, excel].map((p) => p.told);
    assert.equal(new Set(all).size, 4);
    let same = 0;
    while (all.every((told) => told[same] === all[0][same])) same++;
    assert.ok(all.every((told) => same > told.length * 0.7), `only the first ${same} letters are the same`);
    for (const p of [flows, proposals, excel]) assert.deepEqual(p.tools, prefs.tools);
  });

  test("in English no model is told anything in Chinese", async (t) => {
    const c = await app(t);
    await c.ask({ type: "settings.set", patch: { language: "en" } });
    const url = `http://127.0.0.1:${titles.address().port}`, own = c.home.slice(-6);
    await c.ask({ type: "settings.key", name: `main-${own}`, url, key: "sk-main" });
    await c.ask({ type: "settings.quick", name: `quick-${own}`, url, key: "sk-quick" });
    await c.say("Tidy up");
    await c.until("a title", () => c.conversation.title === "整理好的标题");
    for (const quick of [true, false]) await c.ask({ type: "settings.test", quick });
    for (const page of ["prefs", "flows", "proposals", "app:excel"]) await c.ask({ type: "memory.say", page, text: "What is this for?" });
    const mine = () => asked.filter((x) => x.includes(`-${own}"`));
    for (let n = 0; n < 100 && mine().length < 8; n++) await new Promise((done) => setTimeout(done, 50));
    assert.equal(mine().length, 8);
    for (const body of mine()) assert.doesNotMatch(body, /[\u3000-\u303f\u3400-\u9fff\uff00-\uffef]/);
  });

  test("it is told of the key, the folders and the conversation, also after they changed", async (t) => {
    const c = await app(t, { key: "sk-one" });
    let setup = await c.echo("setup");
    assert.deepEqual([setup.model.key, setup.model.url, setup.home], ["sk-one", "https://api.deepseek.com", join(c.home, "memory")]);
    assert.ok(setup.pids.length === 1 && setup.notify.done === true);
    await c.ask({ type: "settings.key", key: "sk-two" });
    await c.ask({ type: "workspace", path: "E:\\演示" });
    setup = await c.echo("setup");
    assert.deepEqual([setup.model.key, setup.trustedDirs], ["sk-two", ["E:\\演示"]]);
    await c.ask({ type: "settings.use", quick: false, id: "model" });
    await c.ask({ type: "settings.use", quick: true, id: null });
    setup = await c.echo("setup");
    assert.deepEqual([setup.model.key, setup.quick], ["sk-one", null], "another one saved before");
    const talk = await c.echo("conversation");
    assert.deepEqual([talk.id, talk.workspace], [c.conversation.id, "E:\\演示"]);
    const first = c.items[0].id;
    await c.ask({ type: "history.delete", id: c.conversation.id, item: first });
    assert.ok(!(await c.echo("conversation")).items.some((i) => i.id === first));
    await c.ask({ type: "conversation.new" });
    assert.equal(c.status.phase, "idle");
    assert.deepEqual((await c.echo("conversation")).items, []);
  });

  test("the window the user was at is passed on, also to one started later", async (t) => {
    const c = await app(t);
    c.send({ type: "target", hwnd: 4711 });
    assert.equal((await c.echo("target")).hwnd, 4711);
    await c.say("die");
    assert.equal((await c.echo("target")).hwnd, 4711);
  });

  test("without a key nothing is sent, and trying again goes on with the same words", async (t) => {
    const c = await app(t, { key: null });
    c.send({ type: "say", text: "做点什么" });
    await c.phase("error");
    assert.deepEqual([c.status.error.kind, c.status.error.canRetry, c.items.length], ["key", true, 0]);
    assert.equal((await c.ask({ type: "conversation.new" })).error, undefined, "nothing is being worked on");
    c.send({ type: "say", text: "做点什么" });
    await c.phase("error");
    await c.ask({ type: "settings.key", key: "sk-test" });
    c.send({ type: "retry" });
    await c.phase("done");
    assert.equal(c.items[0].text, "做点什么");
  });

  test("an error without a key can be put away", async (t) => {
    const c = await app(t, { key: null });
    c.send({ type: "say", text: "做点什么" });
    await c.phase("error");
    c.send({ type: "stop" });
    await c.phase("idle");
  });

  test("the conversation stays while a task runs, and stopping frees it", async (t) => {
    const c = await app(t);
    await c.say("wait", "working");
    assert.ok((await c.ask({ type: "conversation.new" })).error);
    c.send({ type: "stop" });
    await c.phase("done");
    assert.equal(c.status.outcome, "stopped");
    assert.equal((await c.ask({ type: "conversation.new" })).error, undefined);
  });

  test("a folder chosen while a task runs counts from the next one", async (t) => {
    const c = await app(t);
    await c.say("wait", "working");
    await c.ask({ type: "workspace", path: "E:\\演示" });
    c.send({ type: "stop" });
    await c.phase("done");
    assert.equal((await c.echo("conversation")).workspace, "E:\\演示");
  });

  test("a confirmation goes there and back", async (t) => {
    const c = await app(t);
    await c.say("delete", "working");
    await c.until("a confirmation", () => c.confirms.length === 1);
    assert.equal(c.decided, 1);
    c.send({ type: "confirm", id: "c1", yes: false });
    await c.phase("done");
    assert.equal(c.confirms.length, 0);
    assert.equal(c.items.at(-1).yes, false);
  });

  test("a command goes on after its conversation was left, and its end is noted there", async (t) => {
    const c = await app(t);
    await c.say("run it");
    assert.equal(c.runs[0].command, "npm test");
    const first = c.conversation.id;
    await c.ask({ type: "conversation.new" });
    await c.ask({ type: "run.end", id: "r1" });
    await c.until("no command", () => c.runs.length === 0);
    let items = [];
    for (let i = 0; i < 50 && !items.some((x) => x.kind === "notice"); i++) {
      await new Promise((done) => setTimeout(done, 50));
      items = (await c.ask({ type: "history.get", id: first })).data.items;
    }
    assert.equal(items.at(-1).text, "结束了 r1");
    assert.equal(c.items.length, 0);
    await c.ask({ type: "history.delete", id: first });
    await c.ask({ type: "run.end", id: "r1" });   // its conversation is gone
    await c.say("echo setup");
    assert.equal(c.items.length, 2);
    // None is told of any more once the core is gone.
    await c.say("run it");
    await c.say("die");
    assert.deepEqual(c.runs, []);
  });

  test("how commands are asked about reaches it", async (t) => {
    const c = await app(t);
    const told = async () => (await c.say("echo setup"), JSON.parse(c.items.at(-1).text).commands);
    assert.equal(await told(), "auto");
    assert.ok((await c.ask({ type: "settings.set", patch: { commands: "never" } })).error);
    await c.ask({ type: "settings.set", patch: { commands: "ask" } });
    assert.equal(await told(), "ask");
  });

  test("how messages are asked about reaches it, and each is unless the user chose otherwise", async (t) => {
    const c = await app(t);
    const told = async () => (await c.say("echo setup"), JSON.parse(c.items.at(-1).text).messages);
    assert.equal(await told(), "ask");
    await c.ask({ type: "settings.set", patch: { messages: "auto" } });
    assert.equal(await told(), "auto");
  });

  test("when it breaks down the task fails, and the next one works", async (t) => {
    const c = await app(t);
    await c.say("die");
    assert.equal(c.status.outcome, "failed");
    assert.equal(c.items.at(-1).kind, "notice");
    await c.say("garbage");
    assert.equal(c.status.outcome, "ok");
  });

  test("a program that is not there, or ends at once, is an error to try again", async (t) => {
    for (const core of [["C:\\nothing\\python.exe", "x"], [process.execPath, "nothing.mjs"]]) {
      const c = await app(t, { core });
      c.send({ type: "say", text: "做点什么" });
      await c.phase("error");
      assert.deepEqual([c.status.error.kind, c.status.error.canRetry], ["other", true]);
    }
  });

  test("usage is kept with its conversation and never the key", async (t) => {
    const c = await app(t, { key: "sk-very-secret" });
    await c.say("做点什么");
    const d = new Date();
    const today = [d.getFullYear(), d.getMonth() + 1, d.getDate()].map((x) => String(x).padStart(2, "0")).join("-");
    const { data } = await c.ask({ type: "usage.query", from: today, to: today });
    const fast = data.purposes.find((p) => p.purpose === "fast");
    assert.deepEqual([fast.requests, fast.cut, fast.input, fast.cached, fast.cachedOf], [2, 1, 100, 60, 100]);
    assert.equal(data.conversations[0].id, c.conversation.id);
    await c.until("a title", () => c.conversation.title === "整理好的标题");   // the last that is saved
    const files = readdirSync(c.home, { recursive: true, withFileTypes: true }).filter((f) => f.isFile());
    for (const f of files) assert.ok(!readFileSync(join(f.parentPath, f.name), "utf8").includes("sk-very-secret"), f.name);
    assert.ok(!c.log.includes("sk-very-secret"));
  });

  test("the microphone is as the core tells, and failed while there is none", async (t) => {
    const c = await app(t);
    assert.equal(c.mic.state, "off");
    await c.ask({ type: "settings.set", patch: { mic: { enabled: true } } });
    await c.until("listening", () => c.mic.state === "listening");
    c.send({ type: "mic.talk", on: true });
    await c.until("talking", () => c.mic.state === "talking");
    c.send({ type: "mic.talk", on: false });
    await c.until("the words", () => c.text === "说的话");
    c.mics = [];
    await c.say("die");
    await c.until("listening again", () => c.mics.at(-1) === "listening");
    assert.deepEqual(c.mics, ["failed", "listening"]);
    const { quick, mic } = await c.echo("setup");
    assert.deepEqual([quick.name, quick.key, mic], ["small", "sk-quick", { enabled: true, trying: false, soon: false }]);
    for (const [tour, trying, soon] of [["try", false, true], ["hold", true, true], ["listen", true, true], ["say", false, false]]) {
      await c.ask({ type: "settings.set", patch: { tour } });
      assert.deepEqual((await c.echo("setup")).mic, { enabled: true, trying, soon }, tour);
    }
    await c.ask({ type: "settings.set", patch: { tour: "off" } });
  });

  test("nothing is listened to while the computer is locked", async (t) => {
    const c = await app(t);
    const enabled = async () => (await c.echo("setup")).mic.enabled;
    const lock = (on) => c.send({ type: "mic.locked", on });
    const listen = (on) => c.ask({ type: "settings.set", patch: { mic: { enabled: on } } });
    await listen(true);
    await c.until("listening", () => c.mic.state === "listening");
    lock(true);
    await c.until("off", () => c.mic.state === "off");
    c.mics = [];
    await c.say("die");
    assert.equal(await enabled(), false);   // nor by a new process
    assert.ok(c.mics.every((s) => s === "off"), c.mics.join());
    lock(false);
    await c.until("listening again", () => c.mic.state === "listening");
    lock(true);
    await listen(false);
    lock(false);
    assert.equal(await enabled(), false);   // it was turned off
  });

  /** What the stand-in was sent, but for words: [type, whom it is about]. */
  const told = async (c) => (await c.say("told"), JSON.parse(c.items.at(-1).text));
  const states = (items) => items.find((i) => i.kind === "result").files.map((f) => f.state);

  test("jobs are told of with their conversation, and none once the core is gone", async (t) => {
    const c = await app(t);
    await c.say("job");
    const first = c.conversation.id;
    assert.deepEqual([c.jobs.length, c.jobs[0].conversation, c.jobs[0].from], [1, first, undefined]);
    await c.until("a title", () => c.conversation.title === "整理好的标题");
    await c.ask({ type: "conversation.new" });
    await c.until("the title with the job", () => c.jobs[0].from === "整理好的标题");
    const { id } = c.jobs[0];
    await c.ask({ type: "job.answer", conversation: first, id, text: "8081" });
    await c.ask({ type: "job.resume", conversation: first, id });
    assert.equal((await c.echo("job.answer")).text, "8081");
    assert.equal((await c.echo("job.resume")).conversation, first);
    assert.equal(c.conversation.id, first, "which opens its conversation");
    await c.ask({ type: "conversation.new" });
    await c.ask({ type: "job.stop", conversation: first, id });
    await c.until("no job", () => c.jobs.length === 0);
    await c.say("job");
    await c.say("die");
    assert.deepEqual(c.jobs, []);
    assert.match((await c.ask({ type: "job.close", conversation: first })).error, /没有这个功能/, "not for a page");
  });

  test("what is asked about files is answered, each question its own", async (t) => {
    const c = await app(t);
    await c.say("job");
    const about = { conversation: c.conversation.id, id: "f1" };
    const [slow, quick, other] = await Promise.all([
      c.ask({ type: "file.diff", ...about }), c.ask({ type: "file.diff", ...about, since: true }), c.ask({ type: "file.diff", ...about, id: "f2" }),
    ]);
    assert.deepEqual([slow, quick, other].map((r) => r.data[0].text), ["f1", "since", "f2"]);
    assert.equal((await c.ask({ type: "file.restore", ...about, id: "f9" })).error, "没有这个文件的记录");
    assert.match((await c.ask({ type: "file.diff", ...about, id: "die" })).error, /意外退出/);
    assert.equal((await c.ask({ type: "file.diff", ...about, since: true })).data[0].text, "since", "it was started again");
  });

  test("files that were put back are noted in their conversation, open or not", async (t) => {
    const c = await app(t);
    await c.say("job");
    await c.until("a title", () => c.conversation.title === "整理好的标题");
    const conversation = c.conversation.id;
    const saved = () => JSON.parse(readFileSync(join(c.home, "history", conversation + ".json"), "utf8"));
    const at = saved().updatedAt;
    assert.deepEqual((await c.ask({ type: "file.restore", conversation, id: "f1" })).data, { state: "restored", touched: false });
    assert.deepEqual([states(c.items), states(saved().items)], [["restored", "changed"], ["restored", "changed"]]);
    assert.deepEqual((await c.ask({ type: "file.restore", conversation, id: "f2" })).data, { state: "changed", touched: true });
    await c.ask({ type: "conversation.new" });
    assert.equal((await c.ask({ type: "file.restore", conversation, id: "f2", force: true })).data.state, "restored");
    assert.equal((await c.ask({ type: "file.redo", conversation, id: "f1" })).data.state, "changed");
    assert.deepEqual([states(saved().items), saved().updatedAt, c.items.length], [["changed", "restored"], at, 0]);
    assert.deepEqual(c.files.map((f) => [f.conversation, f.files[0].id]), [[conversation, "f1"], [conversation, "f2"], [conversation, "f1"]]);
  });

  test("a task that only waits for a job may be left, and what it tells afterwards does not count", async (t) => {
    const c = await app(t);
    await c.say("await", "working");
    await c.until("waiting", () => c.status.waiting);
    const first = c.conversation.id;
    await c.ask({ type: "workspace", path: "E:\\演示" });   // the same conversation: not told in the middle of the task
    assert.equal((await c.ask({ type: "conversation.new" })).error, undefined);
    await c.until("idle", () => c.status.phase === "idle");
    const talks = (await told(c)).filter(([type]) => type === "conversation").map(([, id]) => id);
    assert.deepEqual(talks.slice(-2), [first, c.conversation.id]);
    assert.equal(talks.filter((id) => id === first).length, 1);
    assert.notEqual(c.status.task, "late");
    assert.equal(c.jobs.length, 1, "the job goes on");
  });

  test("going on after a job opens its conversation first, unless a task is in the way", async (t) => {
    const c = await app(t);
    await c.say("job");
    const conversation = c.conversation.id;
    const go = { type: "job.go", conversation, id: "a1" };
    await c.ask({ type: "conversation.new" });
    const second = c.conversation.id;
    await c.ask({ ...go, yes: false });
    assert.equal(c.conversation.id, second);
    await c.say("wait", "working");
    assert.match((await c.ask({ ...go, yes: true })).error, /还在进行/);
    c.send({ type: "stop" });
    await c.phase("done");
    assert.equal((await c.ask({ ...go, yes: true })).error, undefined);
    assert.equal(c.conversation.id, conversation);
    const seen = (await told(c)).filter(([type]) => type === "conversation" || type === "job.go");
    assert.deepEqual(seen.slice(-2), [["conversation", conversation], ["job.go", "a1"]]);
    assert.equal(seen.filter(([type]) => type === "job.go").length, 2, "not the refused one");
  });

  test("a copy does not offer to put files back", async (t) => {
    const c = await app(t);
    await c.say("job");
    const copy = (await c.ask({ type: "history.fork", id: c.conversation.id })).data;
    const result = (await c.ask({ type: "history.get", id: copy })).data.items.find((i) => i.kind === "result");
    assert.deepEqual([result.files, result.text], [undefined, "改了 2 个文件"]);
    assert.equal(states(c.items).length, 2);
  });

  test("a folder the user trusted in a question stays trusted", async (t) => {
    const c = await app(t);
    await c.say("trust E:\\演示");
    await c.say("trust E:\\演示");
    await c.say("trust 演示");   // not a full path: refused
    assert.deepEqual((await c.echo("setup")).trustedDirs, ["E:\\演示"]);
  });

  test("a yes that goes further is passed on", async (t) => {
    const c = await app(t);
    await c.say("delete", "working");
    await c.ask({ type: "confirm", id: "c1", yes: true, also: true });
    await c.phase("done");
    assert.equal((await c.echo("confirm")).also, true);
  });

  test("a conversation is deleted with all that is kept for it, and nothing else", async (t) => {
    const c = await app(t);
    await c.say("job");
    const first = c.conversation.id;
    const at = (...parts) => join(c.home, ...parts);
    const outside = mkdtempSync(join(tmpdir(), "sightpilot-outside-"));
    t.after(() => rmSync(outside, { recursive: true, force: true }));
    writeFileSync(join(outside, "x.txt"), "外面的文件");
    const near = `${first}-2`;   // begins like it
    for (const id of [first, near]) {
      mkdirSync(at("history", id, "files", "a"), { recursive: true });
      for (const f of ["files/a/copy.txt", "trace.jsonl"]) writeFileSync(at("history", id, f), "x");
      mkdirSync(at("trace"), { recursive: true });
      writeFileSync(at("trace", id + ".jsonl"), "x");
    }
    chmodSync(at("history", first, "files", "a", "copy.txt"), 0o444);
    symlinkSync(outside, at("history", first, "files", "link"), "junction");
    await c.ask({ type: "conversation.new" });
    assert.equal((await c.ask({ type: "history.delete", id: first })).error, undefined);
    assert.deepEqual([existsSync(at("history", first)), existsSync(at("history", first + ".json")), existsSync(at("trace", first + ".jsonl"))], [false, false, false]);
    assert.deepEqual(c.jobs, [], "the core has let go of it");
    assert.deepEqual([readdirSync(outside), readdirSync(at("history", near)).sort(), existsSync(at("trace", near + ".jsonl"))], [["x.txt"], ["files", "trace.jsonl"], true]);
    // The folder itself a link: only that goes.
    await c.say("job");
    const second = c.conversation.id;
    symlinkSync(outside, at("history", second), "junction");
    await c.ask({ type: "conversation.new" });
    assert.equal((await c.ask({ type: "history.delete", id: second })).error, undefined);
    assert.deepEqual([existsSync(at("history", second)), readdirSync(outside)], [false, ["x.txt"]]);
    assert.ok((await c.ask({ type: "history.delete", id: ".." })).error);
  });

  const python = join(root, ".lab/env/office/Scripts/python.exe");
  const csharp = join(artifacts, "bin/Agent/debug/SightPilot.Agent.exe");
  const there = ([program, script]) => existsSync(program) && (script.startsWith("--") || existsSync(script));
  for (const core of [[python, join(root, "experiments/host/host.py")], [csharp, "--host"]]) test(`the program itself starts, takes the messages and ends with the app: ${basename(core[0])}`, { skip: !there(core) }, async (t) => {
    const c = await app(t, { core, key: null });
    c.send({ type: "input", focused: true, text: false });
    c.send({ type: "input", focused: false, text: false });
    c.send({ type: "target", hwnd: 1 });
    // What only it can answer comes back through both sides.
    const gone = await c.ask({ type: "file.diff", conversation: c.conversation.id, id: "f1" });
    assert.match(gone.error ?? "", /没有这条改动的备份/);
    await new Promise((done) => setTimeout(done, 2000));
    assert.ok(!c.log.includes("ended by itself") && !c.log.includes("Traceback") && !c.log.includes("Exception"), c.log);
  });

  const broken = join(artifacts, "bin/AgentCheck/debug/SightPilot.AgentCheck.exe");
  for (const core of [[python, join(root, "experiments/host/broken-core.py")], [broken, "--broken"]]) test(`a task the program died in is gone on with, also from another conversation: ${basename(core[0])}`, { skip: !there(core) }, async (t) => {
    const c = await app(t, { core });
    await c.say("做事");
    const first = c.conversation.id;
    assert.equal(c.status.outcome, "failed");
    await c.until("the task that was left", () => c.jobs?.length === 1);
    assert.deepEqual([c.jobs[0].id, c.jobs[0].title, c.jobs[0].state, c.jobs[0].conversation], ["main", "做事", "left", first]);
    await c.ask({ type: "conversation.new" });
    await c.until("its title", () => c.jobs[0].from);
    await c.ask({ type: "job.resume", conversation: first, id: "main" });
    assert.equal(c.conversation.id, first);
    await c.until("the end", () => c.status.outcome === "ok");
    assert.deepEqual([c.jobs, c.status.task], [[], "做事"]);
    assert.deepEqual(c.items.map((i) => i.kind), ["user", "step", "notice", "reply"]);
    assert.equal(c.items.at(-1).text, "从断的地方接着做完了");
  });
});
