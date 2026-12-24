// Checks that the stand-in core tells usage in the shape of docs/usage-stats.md, with the cases the page has to cope with.
// Run: npm test   (build first: dotnet build app\src\Serve)
import assert from "node:assert/strict";
import { mkdtempSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { test } from "node:test";
import { serve } from "./port.mjs";

const FIELDS = ["requests", "cut", "failed", "input", "output", "reasoning", "images", "cached", "cachedOf"];

async function core(t) {
  const home = mkdtempSync(join(tmpdir(), "sightpilot-"));
  const { child, port } = await serve(["--home", home]);
  const socket = new WebSocket(`ws://localhost:${port}/ws`, { headers: { Origin: "http://localhost" } });
  await new Promise((done, fail) => ((socket.onopen = done), (socket.onerror = fail)));
  t.after(async () => {
    socket.close();
    child.kill();
    await new Promise((done) => child.once("exit", done));
    rmSync(home, { recursive: true, force: true });
  });
  const replies = new Map();
  const c = { status: undefined };
  socket.onmessage = (e) => {
    const m = JSON.parse(e.data);
    if (m.type === "reply") replies.get(m.req)(m);
    if (m.type === "status") c.status = m.status;
  };
  let req = 0;
  c.send = (m) => socket.send(JSON.stringify(m));
  c.ask = (type, args) => new Promise((done) => (replies.set(++req, done), c.send({ type, ...args, req })));
  c.query = async (from, to) => (await c.ask("usage.query", { from, to })).data;
  return c;
}

const day = (back) => {
  const d = new Date();
  d.setDate(d.getDate() - back);
  return [d.getFullYear(), d.getMonth() + 1, d.getDate()].map((n) => String(n).padStart(2, "0")).join("-");
};
const add = (list) => Object.fromEntries(FIELDS.map((k) => [k, list.reduce((sum, u) => sum + u[k], 0)]));

test("the parts add up to the total, and every odd case is there", async (t) => {
  const c = await core(t);
  const all = await c.query("2000-01-01", day(0));
  assert.equal(all.first, all.days[0].date);
  for (const [from, to] of [["2000-01-01", day(0)], [day(6), day(0)], [day(100), day(95)], [day(0), day(0)]]) {
    const r = await c.query(from, to);
    const total = add([r.total]);
    for (const part of ["days", "purposes", "models"]) assert.deepEqual(add(r[part]), total, `${part} ${from} ${to}`);
    assert.ok(r.days.every((d) => d.date >= from && d.date <= to && d.requests > 0));
    assert.ok(r.total.cached <= r.total.cachedOf && r.total.cachedOf <= r.total.input);
  }
  assert.ok(all.total.cut > 0 && all.total.failed > 0 && all.total.cut + all.total.failed < all.total.requests);
  assert.ok(all.models.some((m) => m.cachedOf === 0 && m.input > 0), "one does not tell its hits");
  assert.ok(all.purposes.some((p) => !["fast", "slow", "aim", "watch", "wake", "title", "compact", "review", "memory", "command"].includes(p.purpose)));
  for (const kind of ["open", "idle", "deleted"]) assert.ok(all.conversations.some((x) => x.kind === kind), kind);
  assert.ok(all.first < all.conversationsFrom);
  assert.deepEqual((await c.query(day(100), day(95))).conversations, [], "too old to tell apart");
});

test("a deleted conversation keeps its usage without its title", async (t) => {
  const c = await core(t);
  const before = await c.query(day(29), day(0));
  const gone = before.conversations.find((x) => x.kind === "open");
  await c.ask("history.delete", { id: gone.id });
  const after = await c.query(day(29), day(0));
  assert.deepEqual(after.total, before.total);
  assert.ok(!JSON.stringify(after).includes(gone.id) && !JSON.stringify(after).includes(gone.title));
  const deleted = (r) => r.conversations.find((x) => x.kind === "deleted").input;
  assert.equal(deleted(after), deleted(before) + gone.input);
});

test("a task adds to it, and clearing leaves the conversations alone", async (t) => {
  const c = await core(t);
  const before = (await c.query(day(0), day(0))).total;
  c.send({ type: "dev.play", name: "done" });
  while (c.status?.phase !== "done") await new Promise((done) => setTimeout(done, 100));
  const { tokens } = c.status;
  const after = (await c.query(day(0), day(0))).total;
  for (const k of ["input", "output", "cached", "cachedOf"]) assert.equal(after[k] - before[k], tokens[k], k);
  assert.ok(tokens.cached > 0 && tokens.cached < tokens.cachedOf);
  const { data: talks } = await c.ask("history.list");
  assert.equal((await c.ask("usage.clear")).error, undefined);
  const empty = await c.query("2000-01-01", day(0));
  assert.equal(empty.first, null);
  assert.deepEqual([empty.total.requests, empty.days, empty.purposes, empty.models, empty.conversations], [0, [], [], [], []]);
  assert.deepEqual((await c.ask("history.list")).data, talks);
});

test("dates that make no sense are refused", async (t) => {
  const c = await core(t);
  for (const [from, to] of [[day(0), day(1)], ["2026-13-01", day(0)], ["", day(0)], [undefined, day(0)], ["2026/1/1", day(0)]])
    assert.ok((await c.ask("usage.query", { from, to })).error, `${from} ${to}`);
});
