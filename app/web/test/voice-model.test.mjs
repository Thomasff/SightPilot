// Checks downloading the model that understands speech from stand-ins for the two sites, above all when they do not play along.
// Run: npm test   (build first: dotnet build app\src\Serve)
import assert from "node:assert/strict";
import { createHash, randomBytes } from "node:crypto";
import { closeSync, existsSync, ftruncateSync, mkdirSync, mkdtempSync, openSync, readdirSync, readFileSync, rmSync, writeFileSync, writeSync } from "node:fs";
import { createServer } from "node:http";
import { tmpdir } from "node:os";
import { dirname, join } from "node:path";
import { describe, test } from "node:test";
import { fileURLToPath } from "node:url";
import { freePort, serve } from "./port.mjs";

const STUB = [process.execPath, join(dirname(fileURLToPath(import.meta.url)), "stub-core.mjs")];
const files = { "a.gguf": randomBytes(300_000), "b.gguf": randomBytes(900_000) };
const total = 1_200_000;

/** Sends the files, or what `site.how(name, from, response)` does instead if that returns true. */
async function site(t, how = () => false) {
  const s = { how, asked: [] };
  const server = createServer((req, res) => {
    const name = req.url.slice(1), data = files[name], from = Number(/bytes=(\d+)-/.exec(req.headers.range ?? "")?.[1] ?? 0);
    const trial = /-\d+$/.test(req.headers.range ?? "");   // it only wants to know how fast this is
    s.asked.push({ name, from, trial });
    if (s.how({ name, from, trial, data, res })) return;
    if (req.headers.range) res.writeHead(206, { "Content-Range": `bytes ${from}-${data.length - 1}/${data.length}`, "Content-Length": data.length - from });
    res.end(data.subarray(from));
  });
  const port = await freePort();
  await new Promise((done) => server.listen(port, "localhost", done));
  t.after(() => (server.closeAllConnections(), server.close()));
  s.url = `http://localhost:${port}/`;
  s.got = () => s.asked.filter((a) => !a.trial);
  return s;
}

async function core(t, sites, { folder = mkdtempSync(join(tmpdir(), "sightpilot-")), home = mkdtempSync(join(tmpdir(), "sightpilot-")), settings = {}, hash = (d) => createHash("sha256").update(d).digest("hex") } = {}) {
  writeFileSync(join(home, "settings.json"), JSON.stringify(settings));
  const model = { Folder: "org\\model", Parts: Object.entries(files).map(([Name, d]) => ({ Name, Size: d.length, Hash: hash(d) })), Sources: sites.map((s) => s.url) };
  const { child, port, log } = await serve(["--home", home, "--core", ...STUB, "--voice", folder, "--model", JSON.stringify(model)]);
  const socket = new WebSocket(`ws://localhost:${port}/ws`, { headers: { Origin: "http://localhost" } });
  await new Promise((done, fail) => ((socket.onopen = done), (socket.onerror = fail)));
  const replies = new Map();
  const c = { folder, home, told: [], log, at: join(folder, "org", "model") };
  socket.onmessage = (e) => {
    const m = JSON.parse(e.data);
    if (m.type === "reply") replies.get(m.req)?.(m);
    if (m.type === "voiceModel") ((c.now = m), c.told.at(-1) !== m.state && c.told.push(m.state));
    if (m.type === "settings") c.settings = m.settings;
  };
  let req = 0;
  c.ask = (type, more = {}) => new Promise((done) => (replies.set(++req, done), socket.send(JSON.stringify({ type, req, ...more }))));
  c.until = async (what, test) => {
    for (const end = Date.now() + 30_000; !test(); await new Promise((r) => setTimeout(r, 20))) if (Date.now() > end) assert.fail(`${what}: ${JSON.stringify(c.now)} ${log()}`);
  };
  c.is = (state) => c.until(state, () => c.now?.state === state);
  c.quit = async () => {
    socket.close();
    child.kill();
    await new Promise((done) => (child.exitCode !== null || child.signalCode !== null ? done() : child.once("exit", done)));
  };
  t.after(async () => {
    await c.quit();
    for (const f of [home, folder]) rmSync(f, { recursive: true, force: true });
  });
  socket.send(JSON.stringify({ type: "hello" }));
  await c.until("hello", () => c.now && c.settings);
  return c;
}

const whole = (c, at = c.at) => Object.entries(files).every(([name, d]) => existsSync(join(at, name)) && readFileSync(join(at, name)).equals(d));
/** Another folder, with something of the user's in it. */
function another(t, put = {}) {
  const at = mkdtempSync(join(tmpdir(), "sightpilot 新 位置-"));
  t.after(() => rmSync(at, { recursive: true, force: true }));
  for (const [name, d] of Object.entries({ "own.txt": "own", ...put })) writeFileSync(join(at, name), d);
  return at;
}
/** Sends the first bytes of b.gguf and then nothing, while `s.hold`. */
const holding = (s) => {
  s.hold = true;
  s.how = ({ name, from, trial, data, res }) => {
    if (trial || name !== "b.gguf" || !s.hold || from) return false;
    res.writeHead(200, { "Content-Length": data.length });
    res.write(data.subarray(0, 600_000));
    return true;
  };
  return s;
};

describe("the voice model", { concurrency: 4 }, () => {
  test("is downloaded, checked, found again and deleted", async (t) => {
    const s = await site(t);
    const c = await core(t, [s, await site(t)]);
    assert.deepEqual([c.now.state, c.now.got, c.now.total], ["missing", 0, total]);
    await c.ask("voiceModel.download");
    await c.is("ready");
    assert.deepEqual([c.now.got, c.now.problem, c.told[1], c.told.includes("checking"), whole(c)], [total, undefined, "downloading", true, true]);
    assert.deepEqual(readdirSync(c.at).sort(), Object.keys(files));
    assert.equal((await c.ask("settings.set", { patch: { mic: { enabled: true } } })).error, undefined);
    assert.equal((await c.ask("voiceModel.delete")).error, undefined);
    assert.deepEqual([c.now.state, c.now.got, readdirSync(c.at), c.settings.mic.enabled], ["missing", 0, [], false]);
  });

  test("what is there already is not fetched again", async (t) => {
    const s = await site(t), folder = mkdtempSync(join(tmpdir(), "sightpilot-")), at = join(folder, "org", "model");
    mkdirSync(at, { recursive: true });
    writeFileSync(join(at, "a.gguf"), files["a.gguf"]);
    writeFileSync(join(at, "b.gguf.part"), files["b.gguf"].subarray(0, 500_000));
    const c = await core(t, [s], { folder });
    assert.deepEqual([c.now.state, c.now.got], ["missing", 800_000]);
    await c.ask("voiceModel.download");
    await c.is("ready");
    assert.deepEqual([s.got(), whole(c)], [[{ name: "b.gguf", from: 500_000, trial: false }], true]);
  });

  test("the faster site is taken, and the other one goes on where it breaks off", async (t) => {
    const slow = await site(t, ({ trial, res }) => trial && (setTimeout(() => res.destroy(), 300), true));
    const fast = await site(t, ({ name, from, trial, data, res }) => {
      if (trial || name !== "b.gguf" || from) return false;
      res.writeHead(200, { "Content-Length": data.length });
      res.write(data.subarray(0, 400_000), () => setTimeout(() => res.destroy(), 100));
      return true;
    });
    const c = await core(t, [slow, fast]);
    await c.ask("voiceModel.download");
    await c.is("ready");
    assert.equal(fast.got()[0].name, "a.gguf");
    const [rest] = slow.got();
    assert.ok(rest.name === "b.gguf" && rest.from > 0 && rest.from <= 400_000, JSON.stringify(slow.got()));
    assert.ok(whole(c));
  });

  test("stopping keeps what is there", async (t) => {
    let hold = true;
    const s = await site(t, ({ name, from, trial, data, res }) => {
      if (trial || name !== "b.gguf" || !hold) return false;
      res.writeHead(200, { "Content-Length": data.length });
      res.write(data.subarray(0, 600_000));
      return true;   // and nothing more
    });
    const c = await core(t, [s]);
    await c.ask("voiceModel.download");
    await c.until("the first part", () => c.now.got > 300_000);
    await c.ask("voiceModel.cancel");
    assert.equal(c.now.state, "missing");
    const { got } = c.now;
    assert.ok(got > 300_000 && got < total, String(got));
    hold = false;
    await c.ask("voiceModel.download");
    await c.is("ready");
    assert.deepEqual([s.got().at(-1).from, whole(c)], [got - 300_000, true]);
  });

  test("without a network it waits for one", async (t) => {
    const s = await site(t, ({ res }) => (res.destroy(), true));
    const c = await core(t, [s, await site(t, ({ res }) => (res.destroy(), true))]);
    await c.ask("voiceModel.download");
    await c.until("a problem", () => c.now.problem);
    assert.deepEqual([c.now.state, /连上后/.test(c.now.problem)], ["downloading", true]);
    s.how = () => false;
    await c.is("ready");
    assert.deepEqual([whole(c), c.now.problem, c.told.includes("failed")], [true, undefined, false]);
  });

  test("files that are gone from both sites are not waited for", async (t) => {
    const gone = () => site(t, ({ res }) => (res.writeHead(404).end(), true));
    const c = await core(t, [await gone(), await gone()]);
    await c.ask("voiceModel.download");
    await c.is("failed");
    assert.match(c.now.problem, /找不到这个文件/);
  });

  test("a page of the network or another file is not taken for it", async (t) => {
    const s = await site(t, ({ res }) => (res.end("<html>sign in</html>"), true));
    const c = await core(t, [s]);
    await c.ask("voiceModel.download");
    await c.until("a problem", () => c.now.problem);
    assert.deepEqual([c.now.state, readdirSync(c.at)], ["downloading", []]);
    const w = await site(t);
    const wrong = await core(t, [w], { hash: () => "0".repeat(64) });
    await wrong.ask("voiceModel.download");
    await wrong.is("failed");
    assert.match(wrong.now.problem, /不对/);
    assert.deepEqual([readdirSync(wrong.at), w.got().length], [[], 2]);   // tried once more
  });

  test("it goes where the user wants it before the download, and stays there", async (t) => {
    const s = await site(t), c = await core(t, [s]), to = another(t), own = join(to, "SightPilot-voice");
    assert.deepEqual([c.now.folder, c.now.free > 0], [c.at, true]);
    assert.equal((await c.ask("voiceModel.place", { folder: to })).error, undefined);
    assert.deepEqual([c.now.state, c.now.folder, existsSync(c.at), c.told.includes("moving")], ["missing", own, false, false]);
    await c.ask("voiceModel.download");
    await c.is("ready");
    assert.ok(whole(c, own));
    await c.quit();
    const again = await core(t, [s], { folder: c.folder, home: c.home });
    assert.deepEqual([again.now.state, again.now.folder], ["ready", own]);
    await again.ask("voiceModel.delete");
    assert.deepEqual([again.now.state, readdirSync(own), readFileSync(join(to, "own.txt"), "utf8")], ["missing", [], "own"]);
  });

  test("moved in the middle of the download, it goes on there", async (t) => {
    const s = holding(await site(t)), c = await core(t, [s]), to = another(t), own = join(to, "SightPilot-voice");
    await c.ask("voiceModel.download");
    await c.until("the first part", () => c.now.got > 300_000);
    s.hold = false;
    assert.equal((await c.ask("voiceModel.place", { folder: to })).error, undefined);
    await c.is("ready");
    assert.ok(whole(c, own) && c.told.includes("moving") && s.got().at(-1).from > 0, JSON.stringify([c.told, s.got()]));
    assert.ok(!existsSync(c.at), "nothing is left behind");
    assert.equal((await c.ask("voiceModel.place", { folder: another(t) })).error, undefined);
    assert.ok(c.now.state === "ready" && whole(c, c.now.folder) && !existsSync(own));
  });

  test("one that is there already is checked and used, and stays the user's", async (t) => {
    const s = await site(t), c = await core(t, [s]), theirs = another(t, files);
    const wrong = another(t, { ...files, "b.gguf": randomBytes(files["b.gguf"].length) });
    assert.match((await c.ask("voiceModel.place", { folder: wrong })).error, /不一样/);
    assert.deepEqual([c.now.state, c.now.folder, readdirSync(wrong).length], ["missing", c.at, 3]);
    assert.equal((await c.ask("voiceModel.place", { folder: theirs })).error, undefined);
    assert.deepEqual([c.now.state, c.now.folder, s.asked.length], ["ready", theirs, 0]);
    const to = another(t);
    assert.equal((await c.ask("voiceModel.place", { folder: to })).error, undefined);
    assert.ok(whole(c, join(to, "SightPilot-voice")) && whole(c, theirs), "copied, not moved");
  });

  test("where it cannot go it stays as it was", async (t) => {
    const c = await core(t, [await site(t)]), blocked = another(t, { "SightPilot-voice": "a file" });
    await c.ask("voiceModel.download");
    await c.is("ready");
    for (const [folder, says] of [[join(blocked, "none"), /找不到/], ["relative", /找不到/], [blocked, /没能换到/]]) {
      assert.match((await c.ask("voiceModel.place", { folder })).error, says);
      assert.deepEqual([c.now.state, c.now.folder, whole(c)], ["ready", c.at, true]);
    }
  });

  test("the next start goes on, unless the user stopped it", async (t) => {
    const s = holding(await site(t)), c = await core(t, [s]);
    await c.ask("voiceModel.download");
    await c.until("the first part", () => c.now.got > 300_000);
    await c.quit();
    const again = await core(t, [s], { folder: c.folder, home: c.home });
    await again.until("it to go on", () => again.now.state !== "missing");
    await again.ask("voiceModel.cancel");
    await again.quit();
    const asked = s.asked.length, third = await core(t, [s], { folder: c.folder, home: c.home });
    await new Promise((r) => setTimeout(r, 700));
    assert.deepEqual([third.now.state === "ready" || third.now.state === "missing", s.asked.length], [true, asked]);
  });

  test("put there by hand while it runs, it is checked and used, but not while it is still being copied", async (t) => {
    const s = await site(t), c = await core(t, [s]);
    mkdirSync(c.at, { recursive: true });
    writeFileSync(join(c.at, "a.gguf"), files["a.gguf"]);
    const copying = openSync(join(c.at, "b.gguf"), "w");   // has its full size from the start, as with the Explorer
    ftruncateSync(copying, files["b.gguf"].length);
    await new Promise((r) => setTimeout(r, 2500));
    assert.deepEqual([c.now.state, c.told], ["missing", ["missing"]]);
    writeSync(copying, files["b.gguf"]);
    closeSync(copying);
    await c.is("ready");
    assert.deepEqual([c.told, c.now.got, s.asked.length], [["missing", "checking", "ready"], total, 0]);
  });

  test("others put there are told of once, and make room for the right ones", async (t) => {
    const s = await site(t), c = await core(t, [s]);
    mkdirSync(c.at, { recursive: true });
    writeFileSync(join(c.at, "a.gguf"), files["a.gguf"]);
    writeFileSync(join(c.at, "b.gguf"), randomBytes(files["b.gguf"].length));
    await c.is("failed");
    assert.match(c.now.problem, /不一样/);
    await new Promise((r) => setTimeout(r, 2500));
    assert.deepEqual(c.told, ["missing", "checking", "failed"]);
    await c.ask("voiceModel.download");
    await c.is("ready");
    assert.ok(whole(c));
  });

  test("stopped and at once gone on with or deleted, it does what was asked last", async (t) => {
    const s = holding(await site(t)), c = await core(t, [s]);
    await c.ask("voiceModel.download");
    await c.until("the first part", () => c.now.got > 300_000);
    s.hold = false;
    await Promise.all([c.ask("voiceModel.cancel"), c.ask("voiceModel.download")]);
    await c.is("ready");
    assert.ok(whole(c));
    holding(s);
    await c.ask("voiceModel.delete");
    await c.ask("voiceModel.download");
    await c.until("the first part again", () => c.now.got > 300_000);
    await Promise.all([c.ask("voiceModel.cancel"), c.ask("voiceModel.delete")]);
    assert.deepEqual([c.now.state, c.now.got, readdirSync(c.at)], ["missing", 0, []]);
  });

  test("a folder that is gone is told of", async (t) => {
    const s = await site(t), home = mkdtempSync(join(tmpdir(), "sightpilot-")), at = join(tmpdir(), "sightpilot-none", "SightPilot-voice");
    writeFileSync(join(home, "voice.json"), JSON.stringify({ folder: at, going: true, moving: null }));
    const c = await core(t, [s], { home });
    assert.deepEqual([c.now.state, c.now.problem, c.now.folder, s.asked.length], ["missing", `在 ${at} 没有找到语音识别模型。`, at, 0]);
  });
});
