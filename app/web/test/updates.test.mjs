// Checks looking for a new version against a stand-in for GitHub, above all when the network does not play along.
// Run: npm test   (build first: dotnet build app\src\Serve)
import assert from "node:assert/strict";
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { createServer } from "node:http";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { test } from "node:test";
import { freePort, serve } from "./port.mjs";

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

async function core(t, home, releases) {
  const { child, port } = await serve(["--home", home, "--releases", releases]);
  const socket = new WebSocket(`ws://localhost:${port}/ws`, { headers: { Origin: "http://localhost" } });
  await new Promise((done, fail) => ((socket.onopen = done), (socket.onerror = fail)));
  const replies = new Map();
  const c = { updates: undefined };
  let first;
  const ready = new Promise((done) => (first = done));
  socket.onmessage = (e) => {
    const m = JSON.parse(e.data);
    if (m.type === "reply") replies.get(m.req)(m);
    if (m.type === "updates") ((c.updates = m.updates), first());
  };
  let req = 0;
  c.check = () => new Promise((done) => (replies.set(++req, done), socket.send(JSON.stringify({ type: "updates.check", req }))));
  c.quit = async () => {
    if (child.exitCode !== null || child.signalCode !== null) return;
    socket.close();
    child.kill();
    await new Promise((done) => child.once("exit", done));
  };
  t.after(c.quit);
  socket.send(JSON.stringify({ type: "hello" }));
  await ready;
  return c;
}

const release = (tag_name, body = "") => [200, JSON.stringify({ tag_name, body })];

test("only a newer version counts, and it is remembered", async (t) => {
  const g = await github(t);
  const home = newHome(t);
  let c = await core(t, home, g.url);
  assert.deepEqual([c.updates.version, c.updates.checkedAt, c.updates.latest], ["0.1.0", null, null]);
  assert.match(c.updates.system, /^Windows 1[01] \d+$/);
  for (const [tag, newer] of [["v0.1.0", null], ["0.1", null], ["v0.0.9", null], ["v0.1.1", "0.1.1"], ["V0.10", "0.10.0"], ["1.0.0", "1.0.0"]]) {
    g.answer = release(tag, " 说明 ");
    assert.equal((await c.check()).error, undefined, tag);
    assert.deepEqual(c.updates.latest, newer && { version: newer, notes: "说明" }, tag);
    assert.ok(Math.abs(Date.now() - c.updates.checkedAt) < 10000);
  }
  assert.match(g.asked[0]["user-agent"], /^SightPilot\/0\.1\.0$/);
  await c.quit();
  c = await core(t, home, g.url);
  assert.equal(c.updates.latest.version, "1.0.0");
  await c.quit();
  const file = join(home, "updates.json");
  writeFileSync(file, readFileSync(file, "utf8").replace("1.0.0", "0.1.0"));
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
  g.answer = release("v0.1.0");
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
