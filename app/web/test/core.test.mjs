// Plays the scripts against the stand-in core and checks that it reacts to the user as designed.
// Run: npm test   (build first: dotnet build app\src\Serve)
import assert from "node:assert/strict";
import { chmodSync, mkdirSync, mkdtempSync, readdirSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { describe, test } from "node:test";
import { serve } from "./port.mjs";

/** A core of its own for each test, so they can run side by side. Without the sample conversations, unless asked for. */
async function core(t, { samples = false } = {}) {
  const home = mkdtempSync(join(tmpdir(), "sightpilot-"));
  if (!samples) mkdirSync(join(home, "history"));
  const { child, port, log } = await serve(["--home", home]);
  const socket = new WebSocket(`ws://localhost:${port}/ws`, { headers: { Origin: "http://localhost" } });
  await new Promise((done, fail) => ((socket.onopen = done), (socket.onerror = fail)));
  const state = { items: [], confirms: [], events: [] };
  const checks = new Set();
  const replies = new Map();
  socket.onmessage = (e) => {
    const m = JSON.parse(e.data);
    if (m.type === "reply") return void replies.get(m.req)(m);
    state.events.push(m);
    if (m.type === "status") state.status = m.status;
    if (m.type === "settings") state.settings = m.settings;
    if (m.type === "mic") state.mic = m.mic;
    if (m.type === "jobs") state.jobs = m.jobs;
    if (m.type === "confirms") state.confirms = m.confirms;
    if (m.type === "conversation") ((state.conversation = m.conversation), (state.items = m.conversation.items));
    if (m.type === "item") state.items.push(m.item);
    checks.forEach((c) => c());
  };
  t.after(async () => {
    socket.close();
    child.kill();
    await new Promise((done) => child.once("exit", done));
    rmSync(home, { recursive: true, force: true });
  });
  let req = 0;
  const send = (m) => socket.send(JSON.stringify(m));
  const until = (what, holds, ms = 15000) =>
    new Promise((done, fail) => {
      const timer = setTimeout(() => (checks.delete(check), fail(new Error(`waited for ${what}, got ${JSON.stringify(state.status)}`))), ms);
      const check = () => {
        if (!holds(state)) return;
        clearTimeout(timer);
        checks.delete(check);
        done(state);
      };
      checks.add(check);
      check();
    });
  const ask = (m) => new Promise((done) => (replies.set(++req, done), send({ ...m, req })));
  send({ type: "hello" });
  await until("the first status", (s) => s.status);
  return { home, state, send, until, ask, log, phase: (p) => until(p, (s) => s.status.phase === p) };
}
const sleep = (ms) => new Promise((done) => setTimeout(done, ms));
const play = (c, name) => c.send({ type: "dev.play", name });

describe("the stand-in core", { concurrency: 4 }, () => {
  test("every script is listed and can be read", async (t) => {
    const c = await core(t);
    const { data } = await c.ask({ type: "dev.list" });
    assert.ok(data.length >= 12);
    assert.ok(data.every((s) => s.title && s.about));
  });

  test("typing pauses for as long as there is a draft or focus", async (t) => {
    const c = await core(t);
    c.send({ type: "say", text: "做点什么" });
    await c.phase("working");
    c.send({ type: "input", focused: true, text: false });
    await c.phase("paused");
    assert.equal(c.state.status.pause.why, "typing");
    c.send({ type: "input", focused: false, text: true });
    await sleep(2500);
    assert.equal(c.state.status.phase, "paused");
    const steps = c.state.items.length;
    c.send({ type: "input", focused: false, text: false });
    await sleep(700);
    assert.equal(c.state.status.phase, "paused", "waits a moment after the box is left");
    await c.phase("working");
    assert.equal(c.state.items.length, steps, "nothing was done while paused");
    await c.phase("done");
  });

  test("words in the middle go in and work goes on", async (t) => {
    const c = await core(t);
    play(c, "done");
    await c.phase("working");
    c.send({ type: "input", focused: true, text: true });
    await c.phase("paused");
    c.send({ type: "say", text: "改成第二个" });
    c.send({ type: "input", focused: false, text: false });
    await c.until("work after the words", (s) => s.status.phase === "working", 500);
    await c.until("the answer to the words", (s) => s.items.some((i) => i.text === "好，按新的要求调整。"));
    await c.phase("done");
    assert.equal(c.state.status.outcome, "ok");
  });

  test("the first steps have an example of their own, which stops where the user says", async (t) => {
    const c = await core(t);
    await c.ask({ type: "settings.set", patch: { tour: "do" } });
    c.send({ type: "say", text: "用计算器从 1 加到 30，点按钮连着加，最后再按等于" });
    await c.until("some of it done", (s) => s.items.some((i) => i.text === "点击“加”"));
    c.send({ type: "say", text: "加到 15 就行" });
    await c.phase("done");
    assert.equal(c.state.items.filter((i) => i.text === "点击“等于”").length, 1);
    assert.equal(c.state.status.outcome, "ok");
    assert.ok(!c.state.items.some((i) => i.text?.includes("465")), "it did not go on to the end");
  });

  test("a slip goes on by itself, a change waits for the user", async (t) => {
    const c = await core(t);
    play(c, "touch");
    await c.phase("paused");
    await c.phase("done");
    play(c, "changed");
    await c.until("changed", (s) => s.status.pause?.why === "changed");
    await sleep(2500);
    assert.equal(c.state.status.phase, "paused");
    c.send({ type: "resume" });
    await c.phase("done");
  });

  test("a window the user went to is theirs until they give leave", async (t) => {
    const c = await core(t);
    play(c, "away");
    await c.until("the wait for the window", (s) => s.status.pause?.why === "away");
    assert.equal(c.state.status.pause.app, "Excel");
    await sleep(2500);
    assert.equal(c.state.status.phase, "paused");
    c.send({ type: "resume" });
    await c.phase("done");
  });

  test("a confirmation waits, and each answer has its own ending", async (t) => {
    const c = await core(t);
    for (const [yes, end] of [[false, "没有发送，邮件留在草稿里。"], [true, "周报已发给张伟。"]]) {
      play(c, "confirm");
      await c.until("the question", (s) => s.confirms.length === 1);
      c.send({ type: "say", text: "可以" });
      c.send({ type: "confirm", id: "another", yes: true });
      await sleep(400);
      assert.equal(c.state.confirms.length, 1, "words and stale answers do not count");
      assert.equal(c.state.status.held, "可以", "but the user sees that they were heard");
      c.send({ type: "confirm", id: c.state.confirms[0].id, yes });
      await c.phase("done");
      assert.ok(c.state.items.some((i) => i.text === end));
    }
  });

  test("a question, an error and stopping", async (t) => {
    const c = await core(t);
    play(c, "ask");
    await c.until("the question", (s) => s.status.question);
    c.send({ type: "say", text: "120" });
    await c.phase("done");
    play(c, "error");
    await c.phase("error");
    c.send({ type: "retry" });
    await c.phase("done");
    play(c, "long");
    await c.phase("working");
    c.send({ type: "stop" });
    await c.phase("done");
    assert.equal(c.state.status.outcome, "stopped");
    const count = c.state.items.length;
    await sleep(1500);
    assert.equal(c.state.items.length, count, "nothing happens after stopping");
  });

  test("an answer is shown as it is written, in the bar and beside its target", async (t) => {
    const c = await core(t);
    play(c, "ask");
    await c.phase("asking");
    const marks = c.state.events.filter((e) => e.type === "mark").map((e) => e.mark);
    const whole = marks.at(-1);
    assert.ok(marks.length > 2 && !whole.draft && marks.slice(0, -1).every((m) => m.draft && m.id === whole.id && whole.text.startsWith(m.text)));
    assert.equal(c.state.items.filter((i) => i.marked).length, 1);
    c.send({ type: "say", text: "120" });
    await c.phase("done");
    const { reply, writing } = c.state.status;
    assert.deepEqual([reply, writing], ["C4 已改好。", undefined]);
    assert.ok(c.state.events.some((e) => e.type === "status" && e.status.writing && reply.startsWith(e.status.reply)));

    play(c, "ask");
    const next = await c.until("a mark being written", (s) => s.events.at(-1).type === "mark" && s.events.at(-1).mark.id !== whole.id).then((s) => s.events.at(-1).mark);
    c.send({ type: "stop" });
    await c.until("the mark to go", (s) => s.events.some((e) => e.type === "mark.clear" && e.id === next.id));
    assert.equal(c.state.status.outcome, "stopped");
  });

  test("words during an error try again with them", async (t) => {
    const c = await core(t);
    play(c, "error");
    await c.phase("error");
    c.send({ type: "say", text: "改成“年终总结”" });
    await c.until("the answer to the words", (s) => s.items.some((i) => i.text === "收到，按新的要求继续。"));
    await c.phase("done");
  });

  test("a history that cannot be written does not stop work, nor stopping", async (t) => {
    const c = await core(t);
    play(c, "long");
    await c.phase("working");
    const file = join(c.home, "history", readdirSync(join(c.home, "history"))[0]);
    chmodSync(file, 0o444);
    const steps = c.state.items.length;
    await c.until("more steps", (s) => s.items.length > steps + 1);
    c.send({ type: "stop" });
    await c.phase("done");
    assert.equal(c.state.events.filter((e) => e.type === "toast").length, 1, "said once");
    assert.ok(!readdirSync(join(c.home, "history")).some((f) => f.endsWith(".tmp")));
    chmodSync(file, 0o666);
  });

  test("a broken conversation is told of, and hides no other", async (t) => {
    const c = await core(t);
    play(c, "elevated");
    await c.phase("done");
    const broken = { a: "{", b: "", c: "[]", d: '{"title":1}', e: "null", f: '{"updatedAt":1,"items":[]}' };
    for (const [name, text] of Object.entries(broken)) writeFileSync(join(c.home, "history", `${name}.json`), text);
    const list = async () => (await c.ask({ type: "history.list" })).data;
    const names = (all) => all.filter((d) => d.broken).map((d) => d.id).sort().join("");
    await list();
    const all = await list();
    assert.equal(names(all), "abcdef");
    assert.ok(all.every((d) => d.title && d.updatedAt > 0));
    assert.deepEqual(all.filter((d) => !d.broken).map((d) => d.id), [c.state.conversation.id]);
    for (const id of Object.keys(broken)) {
      for (const type of ["history.get", "conversation.open", "history.fork"])
        assert.equal((await c.ask({ type, id })).error, "这个对话的文件坏了，读不出来");
      assert.equal(c.log().split(`${id}.json`).length, 2, "noted once");
    }
    await c.ask({ type: "history.delete", id: "a" });
    assert.equal(names(await list()), "bcdef");
  });

  test("the title stays when its words are deleted, and all goes with the last entry", async (t) => {
    const c = await core(t);
    c.send({ type: "say", text: "把密码 hunter2 填进表格" });
    await c.phase("working");
    c.send({ type: "stop" });
    await c.phase("done");
    const { id, title } = c.state.conversation;
    const [first, ...others] = [...c.state.items];
    await c.ask({ type: "history.delete", id, item: first.id });
    assert.equal(c.state.conversation.title, title);
    for (const i of others) await c.ask({ type: "history.delete", id, item: i.id });
    assert.notEqual(c.state.conversation.id, id);
    assert.equal(c.state.conversation.title, "新对话");
    assert.deepEqual(readdirSync(join(c.home, "history")), []);
  });

  test("a conversation can be renamed, pinned and forked, also while it is worked on", async (t) => {
    const c = await core(t, { samples: true });
    const list = async () => Object.fromEntries((await c.ask({ type: "history.list" })).data.map((d) => [d.id, d]));
    play(c, "long");
    await c.phase("working");
    const { id } = c.state.conversation;
    for (const one of [id, "sample-chart"]) {
      const before = (await list())[one];
      assert.equal(before.pinned, false);
      assert.equal((await c.ask({ type: "history.rename", id: one, title: "  新的\n名字 " })).error, undefined);
      assert.ok((await c.ask({ type: "history.rename", id: one, title: " \n" })).error);
      await c.ask({ type: "history.pin", id: one, on: true });
      const after = (await list())[one];
      assert.deepEqual([after.title, after.pinned], ["新的 名字", true]);
      const { data: copy } = await c.ask({ type: "history.fork", id: one });
      const forked = (await list())[copy];
      assert.deepEqual([forked.title, forked.pinned, forked.workspace], ["fork · 新的 名字", false, before.workspace]);
      assert.ok(forked.count >= before.count && forked.updatedAt >= before.updatedAt);
      await c.ask({ type: "history.pin", id: one, on: false });
      assert.equal((await list())[one].pinned, false);
    }
    assert.equal((await list())["sample-chart"].updatedAt, 1797732340000, "none of it counts as using it");
    assert.deepEqual([c.state.conversation.id, c.state.conversation.title, c.state.status.phase], [id, "新的 名字", "working"]);
    for (const type of ["rename", "pin", "fork"]) assert.ok((await c.ask({ type: `history.${type}`, id: "nothing", title: "x", on: true })).error);
  });

  test("a new home starts with conversations to look at", async (t) => {
    const c = await core(t, { samples: true });
    const { data } = await c.ask({ type: "history.list" });
    assert.deepEqual(data.map((d) => [d.id, d.count]), [["sample-invite", 19], ["sample-report", 7], ["sample-chart", 7], ["sample-agenda", 5]]);
    await c.ask({ type: "conversation.open", id: "sample-chart" });
    await c.until("the sample", (s) => s.conversation?.id === "sample-chart");
  });

  test("the microphone shows what the settings say", async (t) => {
    const c = await core(t);
    const mic = (state) => c.until("microphone " + state, (s) => s.mic?.state === state);
    await mic("off");
    c.send({ type: "settings.set", patch: { mic: { enabled: true } } });
    await mic("listening");
    await c.until("that it was on to be kept", (s) => s.settings.mic.known);
    c.send({ type: "input", focused: true, text: false });
    await sleep(100);
    assert.equal(c.state.mic.state, "listening", "a caret in the empty box makes no difference");
    c.send({ type: "input", focused: true, text: true });
    await mic("automuted");
    c.send({ type: "input", focused: false, text: true });
    await mic("listening");
    c.send({ type: "input", focused: false, text: false });
    c.send({ type: "settings.set", patch: { mic: { enabled: false } } });
    await mic("off");
    await c.until("it to be off, and known", (s) => !s.settings.mic.enabled && s.settings.mic.known);
    play(c, "voice");
    await mic("hearing");
    await c.phase("done");
    await mic("off");
  });

  test("while another program records it does not listen, unless the user wants it to", async (t) => {
    const c = await core(t);
    c.send({ type: "settings.set", patch: { mic: { enabled: true } } });
    play(c, "others");
    await c.until("the other program", (s) => s.mic?.by === "微信输入法");
    assert.equal(c.state.mic.state, "automuted");
    c.send({ type: "mic.anyway" });
    await c.until("listening again", (s) => s.mic.state === "listening" && !s.mic.by);
  });

  test("words overheard without a task are shown, dropped, or reported as not judged", async (t) => {
    const c = await core(t);
    play(c, "overheard");
    await c.until("the words meant for the assistant", (s) => s.mic?.heard === "把第五行标红", 25000);
    const mics = c.state.events.filter((e) => e.type === "mic").map((e) => e.mic);
    assert.ok(mics.filter((m) => m.draft).every((m) => m.state === "hearing"));
    const at = (holds) => mics.findIndex(holds);
    const order = [at((m) => m.draft === "晚上"), at((m) => m.heard === "晚上想吃什么"), at((m) => m.ignored), at((m) => m.unjudged === "关掉")];
    assert.ok(order[0] >= 0 && order.every((n, i) => i === 0 || n > order[i - 1]), String(order));
  });

  test("a voice that cannot be made out pauses the task until 继续, by itself or by the user", async (t) => {
    const c = await core(t);
    const unclear = () => c.until("the pause", (s) => s.status.phase === "paused" && s.status.pause.why === "unclear");
    const said = () => c.state.items.filter((i) => i.kind === "user").length;
    play(c, "unclear");
    await unclear();
    let from = Date.now();
    assert.ok(Math.abs(c.state.status.pause.until - from - 4000) < 500, "and the page is told when");
    await c.phase("working");
    assert.ok(Math.abs(Date.now() - from - 4000) < 500, "by itself after 4 s");
    await unclear();
    from = Date.now();
    await c.until("the user speaking again", (s) => s.status.pause?.why === "unclear" && s.status.pause.until === undefined);
    await c.phase("working");
    assert.ok(Date.now() - from < 3500, "the user said to go on");
    assert.equal(c.state.mic.heard, "继续");
    assert.equal(said(), 1, "which is no instruction");
    play(c, "unclear");
    await unclear();
    c.send({ type: "input", focused: false, text: true });
    await c.until("the draft", (s) => s.status.pause?.why === "typing");
    await sleep(4300);
    assert.equal(c.state.status.phase, "paused", "a draft still holds it");
    c.send({ type: "resume" });
    await c.phase("working");
  });

  test("a microphone that failed can be started again", async (t) => {
    const c = await core(t);
    c.send({ type: "settings.set", patch: { mic: { enabled: true } } });
    play(c, "mic-failed");
    await c.until("the failure", (s) => s.mic?.state === "failed");
    await c.phase("done");
    assert.equal(c.state.mic.state, "failed", "it stays so after the task");
    c.send({ type: "mic.restart" });
    await c.until("listening again", (s) => s.mic.state === "listening");
  });

  test("what is said while holding goes to the box, and the task waits", async (t) => {
    const c = await core(t);
    play(c, "long");
    await c.phase("working");
    c.send({ type: "mic.talk", on: true });
    await c.phase("paused");
    await sleep(600);
    c.send({ type: "mic.talk", on: false });
    await c.until("the words", (s) => s.events.some((e) => e.type === "mic.text" && e.text));
    c.send({ type: "input", focused: false, text: true });   // as the page does with them
    assert.ok(c.state.events.filter((e) => e.type === "mic.level" && e.level >= 0 && e.level <= 1).length >= 5);
    await sleep(1900);
    assert.equal(c.state.status.phase, "paused", "the words are still in the box");
    assert.equal(c.state.items.filter((i) => i.kind === "user").length, 1, "nothing was sent");
    c.send({ type: "input", focused: false, text: false });
    await c.phase("working");
    const heard = () => c.state.events.filter((e) => e.type === "mic.text").length;
    c.send({ type: "mic.talk", on: true });
    await sleep(600);
    c.send({ type: "mic.talk", on: false, cancel: true });
    c.send({ type: "mic.talk", on: true });
    c.send({ type: "mic.talk", on: false });
    await c.until("too short to make out", (s) => s.mic.unclear);
    await sleep(900);
    assert.equal(heard(), 1, "neither gave any words");
    await c.phase("working");
  });

  test("a job goes on in another conversation, and its offer leads back", async (t) => {
    const c = await core(t);
    play(c, "job-offer");
    await c.phase("done");
    const first = c.state.conversation.id;
    await c.ask({ type: "conversation.new" });
    await c.until("the offer", (s) => s.jobs[0]?.state === "offer");
    const [job] = c.state.jobs;
    assert.deepEqual([job.conversation, job.from, c.state.items.length], [first, "把端口改成 8081，再重启软件看看", 0]);
    await c.ask({ type: "job.go", conversation: first, id: job.id, yes: true });
    assert.equal(c.state.conversation.id, first);
    await c.until("the rest", (s) => s.items.some((i) => i.text?.startsWith("软件已重启")));
  });

  test("a task that waits for its job may be left, and a changed file is asked about", async (t) => {
    const c = await core(t);
    play(c, "job-files");
    await c.until("waiting", (s) => s.status.waiting);
    const conversation = c.state.conversation.id;
    assert.equal((await c.ask({ type: "conversation.new" })).error, undefined);
    await c.until("no job", (s) => s.jobs.length === 0);
    const files = async () => (await c.ask({ type: "history.get", id: conversation })).data.items.find((i) => i.kind === "result").files;
    const [first, second] = await files();
    assert.deepEqual((await c.ask({ type: "file.restore", conversation, id: first.id })).data, { state: "restored", touched: false });
    assert.deepEqual((await c.ask({ type: "file.restore", conversation, id: second.id })).data, { state: "changed", touched: true });
    assert.deepEqual((await c.ask({ type: "file.restore", conversation, id: second.id, force: true })).data, { state: "restored", touched: false });
    assert.deepEqual((await files()).map((f) => f.state).slice(0, 3), ["restored", "restored", "changed"]);
  });

  test("history is kept, listed and deleted", async (t) => {
    const c = await core(t);
    play(c, "elevated");
    await c.phase("done");
    const id = c.state.conversation.id;
    assert.equal((await c.ask({ type: "history.list" })).data[0].id, id);
    assert.ok((await c.ask({ type: "history.get", id: "..\\settings" })).error);
    const first = c.state.items[0].id;
    await c.ask({ type: "history.delete", id, item: first });
    assert.ok(!c.state.items.some((i) => i.id === first));
    await c.ask({ type: "history.delete", id });
    assert.equal((await c.ask({ type: "history.list" })).data.length, 0);
    assert.notEqual(c.state.conversation.id, id);
  });

  test("several conversations are deleted at once, whatever becomes of one", async (t) => {
    const c = await core(t, { samples: true });
    const list = async () => (await c.ask({ type: "history.list" })).data.map((d) => d.id);
    play(c, "long");
    await c.phase("working");
    const { id } = c.state.conversation;
    // The one being worked on: nothing goes.
    assert.ok((await c.ask({ type: "history.delete", ids: ["sample-chart", id] })).error);
    assert.equal((await list()).length, 5);
    assert.ok((await c.ask({ type: "history.delete", ids: ["sample-chart", "..", "sample-agenda"] })).error);
    assert.deepEqual((await list()).sort(), [id, "sample-invite", "sample-report"].sort());
    c.send({ type: "stop" });
    await c.phase("done");
    assert.equal((await c.ask({ type: "history.delete", ids: [id, "sample-report"] })).error, undefined);
    assert.deepEqual(await list(), ["sample-invite"]);
    assert.notEqual(c.state.conversation.id, id);
  });

  test("several conversations get a workspace at once, also the open one", async (t) => {
    const c = await core(t, { samples: true });
    const list = async () => Object.fromEntries((await c.ask({ type: "history.list" })).data.map((d) => [d.id, d]));
    play(c, "elevated");
    await c.phase("done");
    const { id } = c.state.conversation, before = await list(), path = "E:\\演示\\新的";
    assert.equal((await c.ask({ type: "history.workspace", ids: ["sample-chart", id], path })).error, undefined);
    const after = await list();
    for (const one of ["sample-chart", id]) assert.deepEqual([after[one].workspace, after[one].updatedAt], [path, before[one].updatedAt]);
    assert.equal(after["sample-report"].workspace, before["sample-report"].workspace);
    assert.equal(c.state.conversation.workspace, path);
    assert.ok(c.state.settings.trustedDirs.includes(path));
    assert.ok((await c.ask({ type: "history.workspace", ids: ["sample-report"], path: "..\\x" })).error);
    assert.equal((await list())["sample-report"].workspace, before["sample-report"].workspace);
    // One that is not there does not hold up the next.
    assert.ok((await c.ask({ type: "history.workspace", ids: ["nothing", "sample-report"], path })).error);
    assert.equal((await list())["sample-report"].workspace, path);
  });

  test("a conversation can be begun somewhere else, and keeps a name it is given first", async (t) => {
    const c = await core(t);
    const begin = async (more) => (await c.ask({ type: "conversation.new", ...more })).data;
    const id = await begin({ workspace: "E:\\演示" });
    assert.deepEqual([c.state.conversation.id, c.state.conversation.title, c.state.conversation.workspace], [id, "新对话", "E:\\演示"]);
    assert.ok(!c.state.settings.trustedDirs.includes("E:\\演示"), "only choosing a folder trusts it");
    assert.deepEqual((await c.ask({ type: "history.list" })).data, [], "nothing to keep yet");
    await begin();
    assert.equal(c.state.conversation.workspace, "E:\\演示");
    await c.ask({ type: "history.rename", id: c.state.conversation.id, title: "我的" });
    c.send({ type: "say", text: "做点什么" });
    await c.phase("working");
    assert.equal(c.state.conversation.title, "我的");
    assert.ok((await c.ask({ type: "conversation.new", workspace: null })).error, "it is being worked on");
    c.send({ type: "stop" });
    await c.phase("done");
    await begin({ workspace: null });
    assert.equal(c.state.conversation.workspace, null);
  });

  test("choosing a workspace trusts it", async (t) => {
    const c = await core(t);
    c.send({ type: "workspace", path: "E:\\演示" });
    await c.until("the workspace", (s) => s.conversation?.workspace === "E:\\演示");
    assert.ok(c.state.settings.trustedDirs.includes("E:\\演示"));
    assert.ok((await c.ask({ type: "workspace", path: "..\\..\\x" })).error);
    assert.equal(c.state.conversation.workspace, "E:\\演示");
  });
});
