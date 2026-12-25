// Checks how skills are found, installed, switched, deleted and put back.
// Run: npm test   (build first: dotnet build app\src\Serve)
import assert from "node:assert/strict";
import { appendFileSync, existsSync, mkdirSync, mkdtempSync, readdirSync, readFileSync, rmSync, symlinkSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { dirname, join } from "node:path";
import { describe, test } from "node:test";
import { fileURLToPath } from "node:url";
import { serve } from "./port.mjs";

const here = dirname(fileURLToPath(import.meta.url));
const shipped = join(here, "../../fixtures/skills"), english = join(here, "../../fixtures/en/skills");
const OURS = ["documents", "docx", "messages", "pdf", "pptx", "shapes", "sheets", "sightpilot-guide", "webpages", "xlsx"];

/** A data folder, a user's folder and a stand-in for the recycle bin, all of them made up. */
function places(t, bin = true) {
  const top = mkdtempSync(join(tmpdir(), "sightpilot-"));
  t.after(() => rmSync(top, { recursive: true, force: true }));
  const p = { home: join(top, "home"), user: join(top, "user"), bin: join(top, "bin") };
  for (const d of [p.home, p.user, ...(bin ? [p.bin] : [])]) mkdirSync(d);
  p.own = (...at) => join(p.home, "skills", ...at);
  p.shared = (...at) => join(p.user, ".agents/skills", ...at);
  p.state = () => JSON.parse(readFileSync(join(p.home, "skills.json"), "utf8"));
  return p;
}

function put(folder, text) {
  mkdirSync(folder, { recursive: true });
  writeFileSync(join(folder, "SKILL.md"), text ?? `---\nname: x\ndescription: 说明\n---\n正文\n`);
}

async function core(t, { home, user, bin }) {
  const { child, port } = await serve(["--home", home], { env: { ...process.env, USERPROFILE: user, SIGHTPILOT_BIN: bin } });
  const socket = new WebSocket(`ws://localhost:${port}/ws`, { headers: { Origin: "http://localhost" } });
  await new Promise((done, fail) => ((socket.onopen = done), (socket.onerror = fail)));
  const replies = new Map();
  const c = { told: 0 };
  socket.onmessage = (e) => {
    const m = JSON.parse(e.data);
    if (m.type === "reply") replies.get(m.req)(m);
    if (m.type === "skills") c.told++;
  };
  let req = 0;
  c.ask = (type, args) => new Promise((done) => (replies.set(++req, done), socket.send(JSON.stringify({ ...args, type, req }))));
  c.do = async (type, args) => {
    const { error, data } = await c.ask(type, args);
    assert.equal(error, undefined, error);
    return data;
  };
  c.list = () => c.do("skills.list");
  c.one = async (name) => (await c.list()).find((s) => s.name === name);
  c.quit = async () => {
    if (child.exitCode !== null || child.signalCode !== null) return;
    socket.close();
    child.kill();
    await new Promise((done) => child.once("exit", done));
  };
  t.after(c.quit);
  return c;
}

describe("skills", { concurrency: true }, () => {
  test("the preinstalled ones are there from the start", async (t) => {
    const p = places(t);
    const c = await core(t, p);
    const all = await c.list();
    assert.deepEqual(all.map((s) => s.name), OURS);
    for (const s of all) {
      assert.deepEqual([s.source, s.on, s.changed, s.missing], ["preinstalled", true, false, false]);
      assert.ok(s.description.length > 10 && !s.description.includes("\n"));
      for (const f of readdirSync(join(shipped, s.name))) assert.deepEqual(readFileSync(p.own(s.name, f)), readFileSync(join(shipped, s.name, f)));
    }
    assert.deepEqual([p.state().off, Object.keys(p.state().installed)], [[], OURS]);
    assert.ok(!existsSync(join(p.home, "skills.tmp")));
  });

  test("what the user edited or deleted stays that way", async (t) => {
    const p = places(t);
    let c = await core(t, p);
    await c.quit();
    appendFileSync(p.own("pdf", "SKILL.md"), "\n我加的\n");
    writeFileSync(p.own("xlsx", "more.md"), "我加的文件");
    rmSync(p.own("docx"), { recursive: true });
    c = await core(t, p);
    const all = await c.list();
    assert.deepEqual(all.filter((s) => s.changed || s.missing).map((s) => [s.name, s.changed, s.missing]), [["pdf", true, false], ["xlsx", true, false], ["docx", false, true]]);
    assert.equal(all.length, OURS.length);
    assert.ok(readFileSync(p.own("pdf", "SKILL.md"), "utf8").endsWith("我加的\n"));
    assert.ok(!existsSync(p.own("docx")));

    // The one that is gone comes back, the edited ones are not touched by that.
    assert.deepEqual(await c.do("skills.restore", {}), { done: true });
    assert.ok(existsSync(p.own("docx", "LICENSE.txt")));
    assert.equal((await c.one("pdf")).changed, true);
    // An edited one only when it is named, and what the user wrote is in the bin.
    assert.deepEqual(await c.do("skills.restore", { name: "pdf" }), { done: true });
    assert.equal((await c.one("pdf")).changed, false);
    assert.ok(readFileSync(join(p.bin, "pdf", "SKILL.md"), "utf8").endsWith("我加的\n"));
    assert.equal(c.told, 2);
  });

  test("a new version replaces only what the user left alone", async (t) => {
    const p = places(t);
    let c = await core(t, p);
    await c.quit();
    // As if an older version had been installed: its text, and the hash that goes with it.
    const sum = p.state().installed;
    for (const s of ["docx", "pdf"]) writeFileSync(p.own(s, "SKILL.md"), readFileSync(join(shipped, "xlsx", "SKILL.md")));
    writeFileSync(p.own("docx", "LICENSE.txt"), readFileSync(join(shipped, "xlsx", "LICENSE.txt")));
    writeFileSync(join(p.home, "skills.json"), JSON.stringify({ off: ["docx"], installed: { ...sum, docx: sum.xlsx, pdf: sum.xlsx } }));
    c = await core(t, p);
    assert.deepEqual(readFileSync(p.own("docx", "SKILL.md")), readFileSync(join(shipped, "docx", "SKILL.md")));
    assert.deepEqual([(await c.one("docx")).changed, (await c.one("docx")).on], [false, false]);
    assert.equal((await c.one("pdf")).changed, true, "its license is not the old version's, so it was edited");
    assert.deepEqual([p.state().installed.docx, p.state().installed.pdf], [sum.docx, sum.xlsx]);
  });

  test("another language replaces only what the user left alone", async (t) => {
    const p = places(t);
    let c = await core(t, p);
    const text = (from, name) => readFileSync(join(from, name, "SKILL.md"), "utf8");
    const is = (name, from) => assert.equal(readFileSync(p.own(name, "SKILL.md"), "utf8"), text(from, name), name);
    assert.notEqual(text(english, "sheets"), text(shipped, "sheets"));
    appendFileSync(p.own("shapes", "SKILL.md"), "我加的");
    rmSync(p.own("messages"), { recursive: true });
    await c.do("settings.set", { patch: { language: "en" } });
    is("sheets", english);
    assert.ok(readFileSync(p.own("shapes", "SKILL.md"), "utf8").endsWith("我加的"));
    assert.deepEqual([(await c.one("sheets")).changed, (await c.one("shapes")).changed, (await c.one("messages")).missing], [false, true, true]);
    assert.equal(c.told, 1);
    await c.do("skills.restore", { name: "shapes" });
    is("shapes", english);
    await c.quit();
    // Also when it changed while the app was closed.
    rmSync(join(p.home, "settings.json"));
    c = await core(t, p);
    for (const name of ["sheets", "shapes"]) is(name, shipped);
    assert.deepEqual([(await c.list()).filter((s) => s.changed), (await c.one("messages")).missing], [[], true]);
  });

  test("the user's own, and those shared with other assistants", async (t) => {
    const p = places(t);
    put(p.own("pdf"), "---\ndescription: 我自己的 PDF 做法\n---\n");   // there before the app ever was
    put(p.own("周报"), '---\nname: 周报\ndescription: "写\\"周报\\""\n---\n');
    put(p.shared("mail"), "---\r\ndescription: >-\r\n  写邮件，\r\n  也回邮件\r\nlicense: MIT\r\n---\r\n");
    put(p.shared("周报"), "---\ndescription: 被盖住\n---\n");
    mkdirSync(p.own("not one"));
    put(join(p.user, "far"));
    symlinkSync(join(p.user, "far"), p.shared("linked"), "junction");
    const c = await core(t, p);
    assert.deepEqual((await c.list()).filter((s) => s.source !== "preinstalled").map((s) => [s.name, s.description, s.source, s.changed]),
      [["pdf", "我自己的 PDF 做法", "user", false], ["周报", '写"周报"', "user", false], ["mail", "写邮件， 也回邮件", "shared", false]]);
    assert.ok(!("pdf" in p.state().installed));

    assert.match((await c.ask("skills.delete", { name: "mail" })).error, /共用/);
    await c.do("skills.set", { name: "mail", on: false });
    assert.equal((await c.one("mail")).on, false);
    assert.ok(existsSync(p.shared("mail", "SKILL.md")));

    await c.do("skills.delete", { name: "周报" });
    assert.ok(existsSync(join(p.bin, "周报", "SKILL.md")));
    assert.deepEqual([(await c.one("周报")).source, (await c.one("周报")).description], ["shared", "被盖住"]);
  });

  test("switches are kept", async (t) => {
    const p = places(t);
    let c = await core(t, p);
    await c.do("skills.set", { name: "PDF", on: false });
    await c.do("skills.set", { name: "docx", on: false });
    await c.do("skills.set", { name: "docx", on: true });
    assert.deepEqual([p.state().off, c.told], [["pdf"], 3]);
    await c.quit();
    c = await core(t, p);
    assert.deepEqual((await c.list()).filter((s) => !s.on).map((s) => s.name), ["pdf"]);
    await c.do("skills.delete", { name: "pdf" });
    assert.equal((await c.one("pdf")).missing, true);
    await c.do("skills.restore", { name: "pdf" });
    assert.deepEqual([(await c.one("pdf")).on, (await c.one("pdf")).missing], [true, false], "put back, it is switched on");
  });

  test("without a recycle bin it asks first", async (t) => {
    const p = places(t, false);
    const c = await core(t, p);
    put(p.own("mine"));
    appendFileSync(p.own("pdf", "SKILL.md"), "我加的");
    assert.deepEqual(await c.do("skills.delete", { name: "mine" }), { done: false });
    assert.deepEqual(await c.do("skills.restore", { name: "pdf" }), { done: false });
    assert.ok(existsSync(p.own("mine", "SKILL.md")) && (await c.one("pdf")).changed);
    assert.equal(c.told, 0);
    assert.deepEqual(await c.do("skills.delete", { name: "mine", forever: true }), { done: true });
    assert.deepEqual(await c.do("skills.restore", { name: "pdf", forever: true }), { done: true });
    assert.ok(!existsSync(p.own("mine")) && !(await c.one("pdf")).changed);
  });

  test("a name leads nowhere else, and a broken file stops nothing", async (t) => {
    const p = places(t);
    writeFileSync(join(p.home, "skills.json"), "{");
    put(join(p.home, "memory"));
    const c = await core(t, p);
    assert.equal((await c.list()).length, OURS.length);
    for (const name of ["../memory", "..", "", ".", p.own("pdf"), "pdf/", null, 5])
      for (const type of ["skills.delete", "skills.set", ...(name === null ? [] : ["skills.restore"])])
        assert.ok((await c.ask(type, { name, on: false, forever: true })).error, `${type} ${name}`);
    assert.ok(existsSync(join(p.home, "memory", "SKILL.md")));
    assert.deepEqual([(await c.list()).length, readdirSync(p.bin)], [OURS.length, []]);
  });
});
