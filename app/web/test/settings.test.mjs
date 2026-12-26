// Checks what the settings accept, and that the model key stays where it belongs.
// Run: npm test   (build first: dotnet build app\src\Serve)
import assert from "node:assert/strict";
import { existsSync, mkdtempSync, readdirSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { createServer } from "node:http";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { describe, test } from "node:test";
import { serve } from "./port.mjs";

function newHome(t) {
  const home = mkdtempSync(join(tmpdir(), "sightpilot-"));
  t.after(() => rmSync(home, { recursive: true, force: true }));
  return home;
}

/** `heard` is everything that left the core: messages and console output. */
async function core(t, home, ...args) {
  const { child, port, log } = await serve([...args, "--home", home]);
  const c = { settings: undefined, heard: log() };
  child.stdout.on("data", (d) => (c.heard += d));
  child.stderr.on("data", (d) => (c.heard += d));
  const socket = new WebSocket(`ws://localhost:${port}/ws`, { headers: { Origin: "http://localhost" } });
  await new Promise((done, fail) => ((socket.onopen = done), (socket.onerror = fail)));
  const replies = new Map();
  let first;
  const ready = new Promise((done) => (first = done));
  socket.onmessage = (e) => {
    c.heard += e.data;
    const m = JSON.parse(e.data);
    if (m.type === "reply") replies.get(m.req)(m);
    if (m.type === "settings") ((c.settings = m.settings), (c.language = m.language), first());
  };
  let req = 0;
  c.ask = (m) => new Promise((done) => (replies.set(++req, done), socket.send(JSON.stringify({ ...m, req }))));
  c.set = (patch) => c.ask({ type: "settings.set", patch });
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

const usual = { name: "deepseek-flash", url: "https://api.deepseek.com", context: null };

describe("settings", { concurrency: true }, () => {
  test("good values are merged in and kept", async (t) => {
    const home = newHome(t);
    let c = await core(t, home);
    for (const patch of [
      { bar: { show: { say: true }, theme: "dark", scale: 1.3, opacity: 0.8, colors: { working: "#12aBcd" } } },
      { bar: { colors: { asking: "#ffffff" }, position: { at: "custom", x: 0.25, y: 1 } } },
      { hotkey: { kind: "combo", keys: "Ctrl+Shift+Space" }, notify: { done: false }, mic: { enabled: true, hold: { kind: "combo", keys: "Ctrl+Alt+Space" } } },
      { trustedDirs: ["E:\\演示", "\\\\server\\share\\报表"], welcomed: true, core: "csharp" },
      { marks: { fade: false } }, { messages: "auto" }, { tour: "hold" }, { tour: "listen" }, { tour: "say", hints: ["confirm", "stay"] }, { tour: "do" },
    ]) assert.equal((await c.set(patch)).error, undefined, JSON.stringify(patch));
    await c.quit();
    c = await core(t, home);
    const { bar, hotkey, notify, mic, trustedDirs, welcomed, tour, hints, marks, messages, core: runs } = c.settings;
    assert.deepEqual([tour, hints, runs, messages], ["do", ["confirm", "stay"], "csharp", "auto"]);
    assert.deepEqual([bar.show.say, bar.show.step, bar.theme, bar.scale, bar.opacity], [true, true, "dark", 1.3, 0.8]);
    assert.deepEqual(bar.colors, { asking: "#ffffff" }, "colours are replaced whole");
    assert.deepEqual(bar.position, { at: "custom", x: 0.25, y: 1 });
    assert.deepEqual([hotkey, notify, mic, welcomed], [{ kind: "combo", keys: "Ctrl+Shift+Space" }, { done: false, needed: true }, { enabled: true, known: true, hold: { kind: "combo", keys: "Ctrl+Alt+Space" } }, true]);
    assert.equal(trustedDirs.length, 2);
    assert.deepEqual(marks, { fade: false });
    assert.equal(readdirSync(home).filter((f) => f.includes("bad")).length, 0);
    await c.ask({ type: "settings.reset-bar" });
    assert.deepEqual([c.settings.bar.theme, c.settings.bar.scale, c.settings.bar.colors, c.settings.bar.position, c.settings.welcomed], ["system", 1, {}, { at: "top" }, true]);
  });

  test("bad values are refused and change nothing", async (t) => {
    const home = newHome(t);
    const c = await core(t, home);
    const before = structuredClone(c.settings);
    for (const patch of [
      null, [], "x", { other: 1 }, { bar: 1 }, { bar: null }, { bar: { other: 1 } }, { bar: { show: { other: true } } },
      { bar: { show: { step: "true" } } }, { bar: { show: { step: null } } }, { bar: { theme: "pink" } },
      { bar: { scale: 0.84 } }, { bar: { scale: 1.31 } }, { bar: { scale: "1" } }, { bar: { opacity: 0 } }, { bar: { opacity: 1.01 } },
      { bar: { colors: { idle: "#000000" } } }, { bar: { colors: { done: "red" } } }, { bar: { colors: { done: "#000000\n" } } },
      { bar: { colors: { done: "url(http://a)" } } }, { bar: { colors: [] } },
      { bar: { position: { at: "middle" } } }, { bar: { position: { at: "top", x: 1 } } }, { bar: { position: "top" } },
      { bar: { position: { at: "custom", x: 0.5 } } }, { bar: { position: { at: "custom", x: 2, y: 0 } } },
      { hotkey: { kind: "double", key: "Enter" } }, { hotkey: { kind: "combo", keys: "A" } }, { hotkey: { kind: "combo", keys: "Shift+A" } },
      { hotkey: { kind: "combo", keys: "Alt+Ctrl+A" } }, { hotkey: { kind: "combo", keys: "Ctrl+" } }, { hotkey: { kind: "combo", keys: "Alt+F4" } },
      { hotkey: { kind: "combo", keys: "Ctrl+A\n" } }, { hotkey: { kind: "combo", keys: "Ctrl+A", key: "Ctrl" } }, { hotkey: { kind: "double", keys: "Ctrl" } },
      { notify: { done: 1 } }, { core: "java" }, { language: "de" }, { language: null }, { language: "EN" }, { mic: { enabled: "yes" } }, { mic: true }, { mic: { hold: { kind: "key", keys: "Ctrl+K" } } }, { mic: { hold: { kind: "combo", keys: "Shift+A" } } }, { mic: { hold: "off" } }, { welcomed: 1 },
      { messages: "never" }, { messages: true }, { tour: true }, { tour: "on" }, { hints: "stay" }, { hints: [1] }, { hints: [""] }, { hints: null },
      { trustedDirs: "E:\\" }, { trustedDirs: [1] }, { trustedDirs: ["演示"] }, { trustedDirs: ["E:演示"] }, { trustedDirs: ["E:\\a\\..\\b"] },
      { trustedDirs: ["\\\\?\\E:\\a"] }, { trustedDirs: ["E:\\ok", ""] },
      { welcomed: true, bar: { theme: "pink" } },
    ]) assert.ok((await c.set(patch)).error, "took " + JSON.stringify(patch));
    assert.deepEqual((await core(t, home)).settings, before);
    assert.deepEqual(c.settings, before);
  });

  test("it speaks the language chosen, or that of Windows", async (t) => {
    const home = newHome(t);
    let c = await core(t, home);
    const said = async () => (await c.ask({ type: "settings.key", key: "a b" })).error;
    const speaks = async (language, setting) => {
      assert.deepEqual([c.language, c.settings.language], [language, setting]);
      assert.equal(/[a-z]{4}/.test(await said()), language === "en", await said());
    };
    await speaks("zh-CN", "system");
    await c.set({ language: "en" });
    await speaks("en", "en");
    await c.quit();
    c = await core(t, home);
    await speaks("en", "en");
    await c.set({ language: "system" });
    await speaks("zh-CN", "system");
    await c.quit();
    c = await core(t, home, "--language", "en");
    await speaks("en", "system");
    await c.set({ language: "zh-CN" });
    await speaks("zh-CN", "zh-CN");
  });

  test("a page cannot claim there is a key", async (t) => {
    const home = newHome(t);
    let c = await core(t, home);
    for (const model of [{ hasKey: true }, {}, true]) assert.ok((await c.set({ model })).error);
    assert.equal(c.settings.model.hasKey, false);
    await c.quit();
    writeFileSync(join(home, "settings.json"), JSON.stringify({ model: { hasKey: true } }));
    c = await core(t, home);
    assert.equal(c.settings.model.hasKey, false, "nor can the file");
    await c.quit();
    for (const junk of ["", "junk", "anVuaw=="]) {
      writeFileSync(join(home, "model.key"), junk);
      c = await core(t, home);
      assert.deepEqual([c.settings.model.hasKey, c.settings.model.keys], [false, []], "nor can a key file that does not decrypt");
      await c.quit();
    }
  });

  test("the key is kept, replaced and deleted without being shown", async (t) => {
    const home = newHome(t);
    const secret = "sk-made-up-0123456789";
    const second = "sk-another-9876543210";
    let c = await core(t, home);
    let heard = "";
    const hasKey = () => c.settings.model.hasKey;
    const reply = await c.ask({ type: "settings.key", key: `  ${secret}\r\n` });
    assert.deepEqual([reply.error, reply.data, hasKey()], [undefined, null, true]);
    await c.set({ welcomed: true });
    heard += c.heard;
    await c.quit();

    c = await core(t, home);
    assert.equal(hasKey(), true, "still there after a restart");
    const file = readFileSync(join(home, "model.key"), "utf8");
    const change = (key) => c.ask({ type: "settings.key", id: "model", key });
    for (const key of ["   ", "two words", "中文密钥", `${second}\n${second}`, 5, { a: secret }]) {
      assert.ok((await change(key)).error);
      assert.equal(readFileSync(join(home, "model.key"), "utf8"), file, "a refused key leaves the old one");
    }
    assert.ok((await c.ask({ type: "settings.key" })).error, "a new one needs a key");
    for (const key of ["", undefined]) assert.equal((await change(key)).error, undefined);
    assert.equal(readFileSync(join(home, "model.key"), "utf8"), file, "a key left out does not delete");
    assert.equal((await change(second)).error, undefined);
    assert.notEqual(readFileSync(join(home, "model.key"), "utf8"), file);

    heard += c.heard;
    const files = readdirSync(home, { recursive: true, withFileTypes: true }).filter((f) => f.isFile()).map((f) => readFileSync(join(f.parentPath, f.name)));
    const plain = [...files.map(String), ...files.map((f) => Buffer.from(String(f), "base64").toString("latin1")), heard].join("\n");
    for (const s of [secret, second]) assert.ok(!plain.includes(s) && !plain.includes(Buffer.from(s).toString("base64").slice(0, 16)));

    await c.ask({ type: "settings.forget", id: "model" });
    assert.deepEqual([hasKey(), c.settings.model.key, c.settings.model.keys], [false, null, []]);
    assert.ok(!existsSync(join(home, "model.key")));
  });

  test("the quick model is kept, and a key stays with its address", async (t) => {
    const home = newHome(t);
    const [secret, other] = ["sk-quick-0123456789", "sk-other-9876543210"];
    let c = await core(t, home);
    const set = async (name, url = "", key = "") => (await c.ask({ type: "settings.quick", id: c.settings.model.quick?.id, name, url, key })).error;
    const quick = () => {
      if (!c.settings.model.quick) return null;
      const { id, label, ...rest } = c.settings.model.quick;
      assert.deepEqual([id, label], ["quick", "small"]);
      return rest;
    };
    assert.equal(quick(), null);
    assert.equal(await set(" small "), undefined);
    assert.deepEqual(quick(), { name: "small", url: "", hasKey: false });
    for (const [name, url, key] of [
      ["", "https://a.example"], ["", "", secret], ["x", "a.example"], ["x", "http://a.example"], ["x", "file:///c:/a"], ["x", "https://me:pw@a.example"],
      ["x", "https://a.example?key=1"], ["x", "", "two words"], ["x", "https://a.example", 5],
    ]) assert.ok(await set(name, url, key), `took ${name} ${url} ${key}`);
    assert.deepEqual(quick(), { name: "small", url: "", hasKey: false }, "a refused one changes nothing");
    assert.equal(await set("small", "https://a.example/v1/", secret), undefined);
    assert.deepEqual(quick(), { name: "small", url: "https://a.example/v1", hasKey: true });
    await set("smaller", "https://a.example/v1");
    assert.deepEqual(quick(), { name: "smaller", url: "https://a.example/v1", hasKey: true }, "the key stays");
    let heard = c.heard;
    await c.quit();
    c = await core(t, home);
    assert.deepEqual(quick(), { name: "smaller", url: "https://a.example/v1", hasKey: true }, "after a restart too");
    assert.equal(await set("local", "http://localhost:11434/v1"), undefined);
    assert.equal(quick().hasKey, false, "not for another address");
    await set("local", "http://localhost:11434/v1", other);
    await c.ask({ type: "settings.key", key: secret });
    assert.deepEqual([c.settings.model.hasKey, quick().name], [true, "local"]);
    heard += c.heard;
    const plain = heard + ["settings.json", "model.key", "quick.key"].map((f) => readFileSync(join(home, f), "utf8")).join("\n");
    for (const s of [secret, other]) assert.ok(!plain.includes(s));
    await set("");
    assert.equal(quick().name, "local", "nothing is deleted by leaving it empty");
    await c.ask({ type: "settings.forget", quick: true, id: "quick" });
    assert.deepEqual([quick(), existsSync(join(home, "quick.key")), c.settings.model.hasKey], [null, false, true]);
  });

  test("several keys under names of the user's, one of them in use", async (t) => {
    const home = newHome(t);
    let c = await core(t, home);
    const model = () => c.settings.model;
    const labels = (quick) => (quick ? model().quicks : model().keys).map((k) => k.label);
    const put = async (label, key, id) => (await c.ask({ type: "settings.key", id, label, key })).error;
    const use = async (id, quick = false) => (await c.ask({ type: "settings.use", quick, id })).error;
    const forget = async (id, quick = false) => (await c.ask({ type: "settings.forget", quick, id })).error;
    await put("", "sk-a");
    await put(" 公司的 ", "sk-b");
    await put("", "sk-c");
    assert.deepEqual([labels(), model().key], [["默认", "公司的", "默认 2"], "model-3"], "a new one is used at once");
    assert.match(await put("公司的", "sk-d"), /公司的/, "two with one name could not be told apart");
    assert.match(await put("默认", "", "model-2"), /默认/);
    assert.equal(await put("公司", "", "model-2"), undefined);
    assert.deepEqual([labels(), model().key], [["默认", "公司", "默认 2"], "model-3"], "a new name changes nothing else");
    for (const id of ["model-9", "..\\model", "quick", "", null, 5]) assert.ok(await use(id), `took ${id}`);
    for (const id of ["model-9", "..\\model", "", null]) assert.ok(await forget(id), `took ${id}`);
    assert.equal(await use("model-2"), undefined);
    await c.quit();
    c = await core(t, home);
    assert.deepEqual([labels(), model().key, model().hasKey], [["默认", "公司", "默认 2"], "model-2", true], "after a restart too");
    assert.equal(readdirSync(home).filter((f) => f.includes("bad")).length, 0);
    await forget("model-3");
    assert.equal(model().key, "model-2", "another one deleted");
    await forget("model-2");
    assert.deepEqual([labels(), model().key, model().hasKey, readdirSync(home).filter((f) => f.endsWith(".key"))], [["默认"], "model", true, ["model.key"]], "the next is used");

    const quick = async (m) => (await c.ask({ type: "settings.quick", key: "", url: "", ...m })).error;
    await quick({ name: "small", url: "https://a.example/v1", key: "sk-q" });
    await quick({ name: "small", url: "https://b.example/v1" });
    assert.deepEqual([labels(true), model().quick.id, model().quick.hasKey], [["small", "small 2"], "quick-2", false], "a key is not passed on to another");
    await use("quick", true);
    assert.deepEqual([model().quick.url, model().quick.hasKey], ["https://a.example/v1", true]);
    await use(null, true);
    assert.deepEqual([model().quick, labels(true).length, model().key], [null, 2, "model"], "the main model does it, and the others stay");
    await use("quick", true);
    await forget("quick", true);
    assert.deepEqual([model().quick, labels(true)], [null, ["small 2"]], "words do not go to another service unasked");
  });

  test("the main model may be any at a compatible address", async (t) => {
    const home = newHome(t);
    let c = await core(t, home);
    const put = async (m) => (await c.ask({ type: "settings.key", ...m })).error;
    const main = () => { const { id, label, hasKey, ...rest } = c.settings.model.keys.find((k) => k.id === c.settings.model.key); return [label, rest]; };
    await put({ key: "sk-a" });
    assert.deepEqual(main(), ["默认", usual]);
    const other = { name: "big", url: "https://a.example/v1", context: 128000 };
    assert.equal(await put({ ...other, url: other.url + "/", key: "sk-b" }), undefined);
    assert.deepEqual(main(), ["big", other], "called after the model");
    for (const m of [{ name: "" }, { url: "" }, { url: "http://a.example" }, { url: "a.example" }, { context: 63999 }, { context: 100000.5 }, { context: "128000" }, { context: true }])
      assert.ok(await put({ id: "model-2", key: "sk-c", ...m }), `took ${JSON.stringify(m)}`);
    assert.match(await put({ id: "model-2", url: "https://b.example/v1" }), /密钥/, "the key was not meant for there");
    assert.deepEqual(main(), ["big", other], "a refused one changes nothing");
    assert.equal(await put({ id: "model-2", label: "公司的" }), undefined);
    assert.deepEqual(main(), ["公司的", other], "what is left out stays");
    await c.ask({ type: "settings.quick", name: "small", url: "", key: "sk-q" });
    assert.equal(c.settings.model.quick.url, other.url, "its key stays with the address it was given for");
    await c.quit();
    c = await core(t, home);
    assert.deepEqual([main(), readdirSync(home).filter((f) => f.includes("bad"))], [["公司的", other], []], "after a restart too");
    assert.equal(await put({ id: "model-2", name: "bigger", context: null }), undefined);
    assert.deepEqual(main()[1], { ...other, name: "bigger", context: null });
  });

  test("an address that cannot work is refused with what to change", async (t) => {
    const c = await core(t, newHome(t));
    const put = async (url) => (await c.ask({ type: "settings.key", name: "m", url, key: "sk-a" })).error;
    for (const end of ["/responses", "/messages", "/models", "/completions"])
      assert.equal(await put(`https://a.example/v1${end}/`), `接口地址只填到 /v1 为止，去掉后面的 ${end}`);
    assert.equal(await put("https://a.example/v1beta/models"), "接口地址只填到 /v1beta 为止，去掉后面的 /models");
    assert.equal(await put("https://a.example/v1?x=1"), "接口地址不能带 ? 和后面的内容");
    assert.equal(await put("https://a.openai.azure.com/openai/deployments/b/chat/completions?api-version=2024-10-21"), "接口地址不能带 ? 和后面的内容。Azure 的要填 https://资源名.openai.azure.com/openai/v1");
    for (const url of ["https://a.example/v1/chat/completions", "https://a.example/models", "https://a.openai.azure.com/openai/v1"]) assert.equal(await put(url), undefined, url);
  });

  test("only what stays in the local network may go unencrypted", async (t) => {
    const c = await core(t, newHome(t));
    const put = async (url) => (await c.ask({ type: "settings.key", name: "m", url, key: "sk-a" })).error;
    for (const at of ["localhost:11434", "192.168.1.20:11434", "10.0.0.5", "172.16.0.1", "172.31.255.1", "169.254.1.1", "[fd00::1]:8080", "[fe80::1]"])
      assert.equal(await put(`http://${at}/v1`), undefined, at);
    for (const at of ["8.8.8.8", "172.15.0.1", "172.32.0.1", "192.169.1.1", "11.0.0.1", "192.168.1.20.example.com", "10.example.com", "nas", "[2001:db8::1]", "[::ffff:8.8.8.8]"])
      assert.match((await put(`http://${at}/v1`)) ?? "", /https/, at);
  });

  test("what was saved when there was only one is taken over", async (t) => {
    const home = newHome(t);
    let c = await core(t, home);
    await c.ask({ type: "settings.key", key: "sk-main" });
    await c.ask({ type: "settings.quick", name: "small", url: "https://a.example/v1", key: "sk-quick" });
    await c.ask({ type: "settings.key", key: "sk-second" });
    await c.quit();
    const path = join(home, "settings.json");
    const files = () => ["model.key", "quick.key"].map((f) => readFileSync(join(home, f), "utf8"));
    const before = files();
    writeFileSync(path, JSON.stringify({ welcomed: true, model: { hasKey: true, quick: { name: "small", url: "https://a.example/v1", hasKey: true } } }));
    c = await core(t, home);
    const { key, keys, hasKey, quick, quicks } = c.settings.model;
    assert.deepEqual([key, keys, hasKey], ["model", [{ id: "model", label: "默认", hasKey: true, ...usual }, { id: "model-2", label: "默认 2", hasKey: true, ...usual }], true]);
    assert.deepEqual([quick, quicks], [{ id: "quick", label: "默认", name: "small", url: "https://a.example/v1", hasKey: true }, [quick]]);
    assert.deepEqual([files(), c.settings.welcomed, readdirSync(home).filter((f) => f.includes("bad"))], [before, true, []]);
  });

  test("a broken settings file is put aside, not fatal", async (t) => {
    const home = newHome(t);
    const path = join(home, "settings.json");
    const aside = () => readdirSync(home).filter((f) => f.startsWith("settings.bad-"));
    for (const text of ["", "{ \"bar\": ", "null", "[1]", "3", '{ "welcomed": true, "welcomed": true }']) {
      writeFileSync(path, text);
      const c = await core(t, home);
      assert.equal(c.settings.welcomed, false);
      assert.equal(c.settings.bar.theme, "system");
      assert.ok(aside().some((f) => readFileSync(join(home, f), "utf8") === text), text);
      assert.equal((await c.set({ bar: { theme: "dark" } })).error, undefined, "can be saved again");
      await c.quit();
      aside().forEach((f) => rmSync(join(home, f)));
    }
    writeFileSync(path, JSON.stringify({ welcomed: true, old: 1, bar: { scale: 99, theme: "light" }, trustedDirs: ["E:\\演示"] }));
    const c = await core(t, home);
    assert.deepEqual([c.settings.welcomed, c.settings.bar.scale, c.settings.bar.theme, c.settings.trustedDirs, c.settings.old], [true, 1, "light", ["E:\\演示"], undefined], "what is usable is kept");
    assert.equal(aside().length, 1);
  });

  // "localhost" is IPv6 first, where nobody listens: a service whose IPv6 leads nowhere looks the same, only slower.
  test("a service is reached at the address that answers first", async (t) => {
    const service = createServer((_, answer) => answer.writeHead(200, { "Content-Type": "text/event-stream" })
      .end('data: {"choices":[{"delta":{"content":"好"},"finish_reason":"stop"}]}\n\ndata: [DONE]\n\n'));
    await new Promise((done) => service.listen(0, "127.0.0.1", done));
    t.after(() => service.close());
    const took = [];
    for (let i = 0; i < 3 && took.every((ms) => ms >= 1800); i++) {   // by itself .NET takes 2 s and more; a busy computer is slow now and then
      const c = await core(t, newHome(t));
      assert.equal((await c.ask({ type: "settings.quick", name: "local", url: `http://localhost:${service.address().port}/v1`, key: "k" })).error, undefined);
      const { data, error } = await c.ask({ type: "settings.test", quick: true });
      assert.equal(error, undefined);
      took.push(data.ms);
    }
    assert.ok(took.at(-1) < 1800, took.join(" "));
  });

  test("a service that refuses is told of in its own words, without the key", async (t) => {
    let status, body;
    const service = createServer((_, answer) => answer.writeHead(status).end(typeof body === "string" ? body : JSON.stringify(body)));
    await new Promise((done) => service.listen(0, "127.0.0.1", done));
    t.after(() => service.close());
    const c = await core(t, newHome(t));
    const at = `http://127.0.0.1:${service.address().port}`;
    const test = async (url, ...answer) => {
      [status, body] = answer;
      assert.equal((await c.ask({ type: "settings.quick", id: c.settings.model.quick?.id, name: "m", url, key: "secret-key" })).error, undefined);
      return (await c.ask({ type: "settings.test", quick: true })).error;
    };
    const v1 = at + "/v1";
    assert.equal(await test(v1, 400, { error: { message: "bad  field for secret-key" } }), "模型服务不接受这次请求（400）。服务商的说明：bad field for ***");
    assert.equal(await test(v1, 400, { error: { message: "Not in good standing", code: "Arrearage" } }), "模型账户的余额或额度用完了。服务商的说明：Not in good standing");
    assert.equal(await test(v1, 403, { error: { message: "Exhausted", code: "AllocationQuota.FreeTierOnly" } }), "模型账户的余额或额度用完了。服务商的说明：Exhausted");
    assert.equal(await test(v1, 400, 'data: {"error":{"message":"As a line"}}\n\n'), "模型服务不接受这次请求（400）。服务商的说明：As a line");
    assert.equal(await test(v1, 401, { error: { message: "wrong: secr***" } }), "模型不接受这个密钥，请检查有没有填错");
    const few = (limit) => ({ error: { message: `Your account org-1a / proj-2b <ak-3c> request reached organization (m) RPM rate limit, limit: ${limit}, see`, type: "rate_limit_reached_error" } });
    assert.equal(await test(v1, 429, few(3)), "这个模型账户能发的请求太少，操作电脑不够用。通常充值后会放宽，也可以换一家模型。服务商的说明：Your account request reached organization (m) RPM rate limit, limit: 3, see");
    assert.equal(await test(v1, 429, few(100)), "请求太频繁，或额度用完了，请稍后再试。服务商的说明：Your account request reached organization (m) RPM rate limit, limit: 100, see");
    assert.equal(await test(v1, 404, { error: "model 'm' not found" }), "没有找到这个模型，请检查接口地址和模型名称。服务商的说明：model 'm' not found");
    assert.equal(await test(at, 404, "<html>"), "没有找到这个模型，请检查接口地址和模型名称。接口地址通常以 /v1 结尾");
    assert.equal(await test(at, 200, "<html>"), "收到的不是模型的回答，请检查接口地址和网络。接口地址通常以 /v1 结尾");
    assert.equal(await test(v1, 200, 'data: {"error":{"message":"Insufficient balance"}}\n\n'), "模型账户的余额或额度用完了。服务商的说明：Insufficient balance");
  });

  // Gemini and others give a call something to be sent back, and refuse the next request without it: nothing works in the background then.
  test("the test goes on after the first call, with what came with it", async (t) => {
    let strict;
    const seen = [];
    const extra_content = { google: { thought_signature: "sig" } };
    const service = createServer((req, answer) => {
      let body = "";
      req.setEncoding("utf8").on("data", (d) => (body += d)).on("end", () => {
        const b = JSON.parse(body);
        seen.push(b);
        if (b.messages.length > 1 && strict) return answer.writeHead(400).end();
        const delta = b.messages.length > 1 || !b.tools ? { content: "好" }
          : { reasoning_content: "想", tool_calls: [{ index: 0, id: "1", function: { name: "click", arguments: '{"x":760,"y":420}' }, extra_content }] };
        answer.writeHead(200, { "Content-Type": "text/event-stream" }).end(`data: ${JSON.stringify({ choices: [{ delta, finish_reason: "stop" }] })}\n\n`);
      });
    });
    await new Promise((done) => service.listen(0, "127.0.0.1", done));
    t.after(() => service.close());
    const c = await core(t, newHome(t));
    await c.ask({ type: "settings.key", name: "m", url: `http://127.0.0.1:${service.address().port}/v1`, key: "k" });
    for (strict of [false, true]) {
      const { sees, tools } = (await c.ask({ type: "settings.test", quick: false })).data;
      assert.deepEqual([sees, tools], ["yes", !strict]);
    }
    const [, call, result] = seen[2].messages;
    assert.deepEqual(call, { role: "assistant", content: "", reasoning_content: "想", tool_calls: [{ id: "1", type: "function", function: { name: "click", arguments: '{"x":760,"y":420}' }, extra_content }] });
    assert.deepEqual([result.role, result.tool_call_id], ["tool", "1"]);
  });

  test("one that takes no tools is still asked about the picture", async (t) => {
    let blind;
    const service = createServer((req, answer) => {
      let body = "";
      req.setEncoding("utf8").on("data", (d) => (body += d)).on("end", () => {
        const b = JSON.parse(body), picture = Array.isArray(b.messages[0].content);
        if (b.tools || (picture && blind)) return answer.writeHead(400).end();
        answer.writeHead(200, { "Content-Type": "text/event-stream" })
          .end(`data: ${JSON.stringify({ choices: [{ delta: { content: picture ? "760, 420" : "好" }, finish_reason: "stop" }] })}\n\n`);
      });
    });
    await new Promise((done) => service.listen(0, "127.0.0.1", done));
    t.after(() => service.close());
    const c = await core(t, newHome(t));
    await c.ask({ type: "settings.key", name: "m", url: `http://127.0.0.1:${service.address().port}/v1`, key: "k" });
    for (blind of [false, true]) {
      const { sees, tools } = (await c.ask({ type: "settings.test", quick: false })).data;
      assert.deepEqual([sees, tools], [blind ? "no" : "yes", false]);
    }
  });

  test("what a model thought before its answer is no part of it", async (t) => {
    let delta;
    const service = createServer((_, answer) => answer.writeHead(200, { "Content-Type": "text/event-stream" })
      .end(`data: ${JSON.stringify({ choices: [{ delta, finish_reason: "stop" }] })}\n\n`));
    await new Promise((done) => service.listen(0, "127.0.0.1", done));
    t.after(() => service.close());
    const c = await core(t, newHome(t));
    await c.ask({ type: "settings.key", name: "m", url: `http://127.0.0.1:${service.address().port}/v1`, key: "k" });
    const thought = { type: "thinking", thinking: [{ type: "text", text: "1, 2" }] };   // as Mistral writes it
    for (const [content, sees, thinks, reasoning_content] of [
      ["<think>1, 2</think>\n760, 420", "yes", true], ["<think>maybe 760, 420", "no", true],
      [[thought, { type: "text", text: "760, 420" }], "yes", true], [[thought], "no", true],
      ["760, 420", "yes", true, "1, 2"], ["760, 420", "yes", false],
    ]) {
      delta = { content, reasoning_content };
      const { data } = await c.ask({ type: "settings.test", quick: false });
      assert.deepEqual([data.sees, data.thinks], [sees, thinks], JSON.stringify(delta));
    }
  });
});
