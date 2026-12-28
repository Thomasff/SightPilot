// Checks looking for a new version against a stand-in for GitHub, above all when the network does not play along.
// Run: npm test   (build first: dotnet build app\src\Serve)
import assert from "node:assert/strict";
import { createHash, randomBytes } from "node:crypto";
import { existsSync, mkdirSync, mkdtempSync, readdirSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { createServer } from "node:http";
import { tmpdir } from "node:os";
import { dirname, join } from "node:path";
import { test } from "node:test";
import { fileURLToPath } from "node:url";
import { freePort, serve } from "./port.mjs";

const here = dirname(fileURLToPath(import.meta.url));
const STUB = [process.execPath, join(here, "stub-core.mjs")];
const VERSION = /<Version>(.+?)</.exec(readFileSync(join(here, "../../Directory.Build.props"), "utf8"))[1];
const NEXT = VERSION.replace(/\d+$/, (n) => +n + 1);

function newHome(t, settings) {
  const home = mkdtempSync(join(tmpdir(), "sightpilot-"));
  t.after(() => rmSync(home, { recursive: true, force: true }));
  if (settings) writeFileSync(join(home, "settings.json"), JSON.stringify(settings));
  return home;
}

/** Answers as `g.answer` says: [status, body], or null to cut the line. */
async function github(t) {
  const g = { answer: [200, "{}"], asked: [] };
  const server = createServer((req, res) => {
    g.asked.push(req.headers);
    if (!g.answer) return req.socket.destroy();
    res.writeHead(g.answer[0]).end(g.answer[1]);
  });
  const port = await freePort();
  await new Promise((done) => server.listen(port, "localhost", done));
  t.after(() => (server.closeAllConnections(), server.close()));
  g.url = `http://localhost:${port}/latest`;
  return g;
}

async function core(t, home, releases, more = []) {
  const { child, port, log } = await serve(["--home", home, "--releases", releases, ...more, ...(more.length ? ["--core", ...STUB] : [])]);
  const socket = new WebSocket(`ws://localhost:${port}/ws`, { headers: { Origin: "http://localhost" } });
  await new Promise((done, fail) => ((socket.onopen = done), (socket.onerror = fail)));
  const replies = new Map();
  const c = { updates: undefined, told: [], log };
  let first;
  const ready = new Promise((done) => (first = done));
  socket.onmessage = (e) => {
    const m = JSON.parse(e.data);
    if (m.type === "reply") replies.get(m.req)(m);
    if (m.type === "updates") ((c.updates = m.updates), first());
    if (m.type === "update") ((c.update = m), c.told.at(-1) !== m.state && c.told.push(m.state));
  };
  let req = 0;
  c.check = () => new Promise((done) => (replies.set(++req, done), socket.send(JSON.stringify({ type: "updates.check", req }))));
  c.ask = (type, m = {}) => new Promise((done) => (replies.set(++req, done), socket.send(JSON.stringify({ type, req, ...m }))));
  c.is = async (state) => {
    for (const end = Date.now() + 25_000; c.update?.state !== state; await new Promise((r) => setTimeout(r, 20))) if (Date.now() > end) assert.fail(`${state}: ${JSON.stringify(c.update)} ${log()}`);
  };
  c.quit = async () => {
    if (child.exitCode !== null || child.signalCode !== null) return;
    socket.close();
    child.kill();
    await new Promise((done) => child.once("exit", done));
  };
  t.after(c.quit);
  socket.send(JSON.stringify({ type: "hello" }));
  await ready;
  for (let i = 0; more.length && !c.update && i < 250; i++) await new Promise((r) => setTimeout(r, 20));
  return c;
}

const release = (tag_name, body = "") => [200, JSON.stringify({ tag_name, body })];

test("only a newer version counts, and it is remembered", async (t) => {
  const g = await github(t);
  const home = newHome(t);
  let c = await core(t, home, g.url);
  assert.deepEqual([c.updates.version, c.updates.checkedAt, c.updates.latest], [VERSION, null, null]);
  assert.match(c.updates.system, /^Windows 1[01] \d+$/);
  for (const [tag, newer] of [[`v${VERSION}`, null], ["0.1", null], ["v0.0.9", null], [`v${NEXT}`, NEXT], ["V0.10", "0.10.0"], ["1.0.0", "1.0.0"]]) {
    g.answer = release(tag, " 说明 ");
    assert.equal((await c.check()).error, undefined, tag);
    assert.deepEqual(c.updates.latest, newer && { version: newer, notes: "说明", size: null }, tag);
    assert.ok(Math.abs(Date.now() - c.updates.checkedAt) < 10000);
  }
  assert.equal(g.asked[0]["user-agent"], `SightPilot/${VERSION}`);
  await c.quit();
  c = await core(t, home, g.url);
  assert.equal(c.updates.latest.version, "1.0.0");
  await c.quit();
  const file = join(home, "updates.json");
  writeFileSync(file, readFileSync(file, "utf8").replace("1.0.0", VERSION));
  c = await core(t, home, g.url);
  assert.equal(c.updates.latest, null, "no news once it is installed");
  await c.quit();
  writeFileSync(file, "{ broken");
  c = await core(t, home, g.url);
  assert.deepEqual([c.updates.checkedAt, c.updates.latest], [null, null]);
});

test("every kind of failure is told, and what was known stays", async (t) => {
  const g = await github(t);
  const c = await core(t, newHome(t), g.url);
  g.answer = release("v0.3.0");
  await c.check();
  const known = structuredClone(c.updates);
  for (const [answer, says] of [
    [null, /连不上/], [[404, "{}"], /没有找到/], [[403, "{}"], /过一小时/], [[429, ""], /过一小时/], [[502, ""], /502/],
    [[200, "<html>login</html>"], /不是版本信息/], [[200, ""], /不是版本信息/], [[200, "[]"], /不是版本信息/], [[200, "{}"], /不是版本信息/],
    [release("nightly"), /不是版本信息/], [release(5), /不是版本信息/], [[200, " ".repeat(2 << 20)], /./],
  ]) {
    g.answer = answer;
    const { error } = await c.check();
    assert.match(error ?? "", says, JSON.stringify(answer)?.slice(0, 60));
    assert.ok(!error.includes("内部错误"), error);
    assert.deepEqual(c.updates, known);
  }
  g.answer = release(`v${VERSION}`);
  assert.equal((await c.check()).error, undefined);
  assert.equal(c.updates.latest, null, "a version that was withdrawn is gone");
});

test("a server that never answers is given up", async (t) => {
  const silent = createServer(() => {});
  const port = await freePort();
  await new Promise((done) => silent.listen(port, "localhost", done));
  t.after(() => (silent.closeAllConnections(), silent.close()));
  const c = await core(t, newHome(t), `http://localhost:${port}/`);
  assert.match((await c.check()).error, /没有回应/);
});

test("by itself it looks once a day, if it may", async (t) => {
  const g = await github(t);
  g.answer = release("v0.2.0");
  const asked = async (settings, checkedAt) => {
    const home = newHome(t, settings);
    if (checkedAt) writeFileSync(join(home, "updates.json"), JSON.stringify({ checkedAt, latest: null }));
    g.asked = [];
    const c = await core(t, home, g.url);
    await new Promise((done) => setTimeout(done, 1500));
    const known = c.updates.latest?.version;
    await c.quit();
    return [g.asked.length, known];
  };
  const hours = (n) => Date.now() + n * 3600000;
  assert.deepEqual(await asked({ welcomed: true }), [1, "0.2.0"]);
  assert.deepEqual(await asked({ welcomed: true }, hours(-25)), [1, "0.2.0"]);
  assert.deepEqual(await asked({ welcomed: true }, hours(-23)), [0, undefined]);
  assert.deepEqual(await asked({ welcomed: true }, hours(24 * 365)), [1, "0.2.0"], "the clock was wrong");
  assert.deepEqual(await asked({ welcomed: false }), [0, undefined], "not before the first-run page is done");
  assert.deepEqual(await asked({ welcomed: true, updates: { auto: false } }), [0, undefined]);
});

test("an installer that is no newer than this is deleted, one to go on with is not", async (t) => {
  const g = await github(t), home = newHome(t), folder = join(home, "update");
  mkdirSync(folder);
  const names = [`SightPilot-${VERSION}-Setup.exe`, "SightPilot-0.0.1-Setup.exe.part", `SightPilot-${NEXT}-Setup.exe.part`, "SightPilot-x.txt"];
  for (const n of names) writeFileSync(join(folder, n), "x");
  await core(t, home, g.url, ["--installs"]);
  assert.deepEqual(readdirSync(folder).sort(), names.slice(2).sort());
});

test("the installer is downloaded, checked and started when nobody is in the middle of something", async (t) => {
  const data = randomBytes(3 << 20), name = "SightPilot-0.2.0-Setup.exe";
  let hold = false;
  let asked = 0;
  const files = createServer((req, res) => {
    asked++;
    const from = Number(/bytes=(\d+)-/.exec(req.headers.range ?? "")?.[1] ?? 0);
    res.writeHead(req.headers.range ? 206 : 200, { "Content-Length": data.length - from, ...(req.headers.range && { "Content-Range": `bytes ${from}-${data.length - 1}/${data.length}` }) });
    if (hold) res.write(data.subarray(from, from + 100_000));
    else res.end(data.subarray(from));
  });
  const port = await freePort();
  await new Promise((done) => files.listen(port, "localhost", done));
  t.after(() => (files.closeAllConnections(), files.close()));
  const g = await github(t);
  const offer = (assets) => (g.answer = [200, JSON.stringify({ tag_name: "v0.2.0", body: "", assets })]);
  const asset = (more = {}) => ({ name, size: data.length, digest: "sha256:" + createHash("sha256").update(data).digest("hex"), browser_download_url: `http://localhost:${port}/${name}`, ...more });
  const home = newHome(t), at = join(home, "update", name);
  let c = await core(t, home, g.url, ["--installs"]);
  assert.deepEqual([c.updates.installs, c.update.state], [true, "none"]);
  const fails = async (assets, says) => {
    offer(assets);
    assert.equal((await c.ask("update.install")).error, undefined);
    await c.is("failed");
    assert.match(c.update.problem, says);
  };
  await fails([asset({ name: "notes.txt" })], /没有安装包/);
  assert.equal(c.updates.latest.size, null);
  await fails([asset({ digest: null })], /没有安装包/);
  assert.equal(c.updates.latest.size, data.length);
  await fails([asset({ digest: "sha256:" + "0".repeat(64) })], /不对/);

  offer([asset()]);
  hold = true;
  await c.ask("update.install");
  for (let i = 0; !(c.update.got > 0) && i < 500; i++) await new Promise((r) => setTimeout(r, 20));
  assert.deepEqual([c.update.state, c.update.total], ["downloading", data.length]);
  await c.ask("update.cancel");
  assert.equal(c.update.state, "none");

  hold = false;
  await c.ask("input", { focused: true, text: true });
  await c.ask("update.install");
  await c.is("waiting");
  assert.match(c.update.problem, /输入框/);
  await c.ask("input", { focused: true, text: false });
  await c.is("counting");
  assert.ok(Math.abs(c.update.until - Date.now() - 10_000) < 1500);
  await c.ask("update.cancel");
  assert.deepEqual([c.update.state, readFileSync(at).equals(data)], ["none", true]);
  assert.doesNotMatch(c.log(), /install /);

  const before = asked;
  await c.ask("update.install");
  await c.is("counting");
  assert.equal(asked, before, "what was downloaded is kept");
  await c.is("installing");
  for (let i = 0; !c.log().includes("install ") && i < 100; i++) await new Promise((r) => setTimeout(r, 20));
  assert.equal(/install (.+)/.exec(c.log())[1].trim(), at);
  assert.equal(JSON.parse(readFileSync(join(home, "update.json"), "utf8")).to, "0.2.0");
  await c.quit();

  c = await core(t, home, g.url, ["--installs"]);   // still the old one
  assert.deepEqual([c.update.state, /没有装好/.test(c.update.problem), existsSync(at)], ["failed", true, true]);
  await c.quit();
  writeFileSync(join(home, "update.json"), JSON.stringify({ to: c.updates.version }));
  c = await core(t, home, g.url, ["--installs"]);
  assert.deepEqual([c.update.state, existsSync(at)], ["done", false]);
  await c.quit();
  c = await core(t, home, g.url, ["--installs"]);
  assert.equal(c.update.state, "none");
});

test("what is not installed cannot be replaced", async (t) => {
  const { child, port } = await serve(["--home", newHome(t), "--core", ...STUB]);
  t.after(() => child.kill());
  const socket = new WebSocket(`ws://localhost:${port}/ws`, { headers: { Origin: "http://localhost" } });
  await new Promise((done) => (socket.onopen = done));
  const reply = new Promise((done) => (socket.onmessage = (e) => JSON.parse(e.data).type === "reply" && done(JSON.parse(e.data))));
  socket.send(JSON.stringify({ type: "update.install", req: 1 }));
  assert.match((await reply).error, /不是安装的/);
  socket.close();
});
