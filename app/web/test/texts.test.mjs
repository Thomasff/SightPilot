// Checks that both languages say everything, and that no page has words of its own.
// Run: npm test
import assert from "node:assert/strict";
import { readdirSync, readFileSync } from "node:fs";
import { dirname, join, relative } from "node:path";
import { fileURLToPath } from "node:url";
import { describe, test } from "node:test";
import { createServer } from "vite";
import { added, cutShort, waited } from "../src/steps.ts";

const web = join(dirname(fileURLToPath(import.meta.url)), "..");
const read = (...path) => readFileSync(join(web, ...path), "utf8");
const han = /[\u3400-\u9fff\u3000-\u303f\uff00-\uffef]/;

/** { "bar.phase.idle": "…" } */
const flat = (tree, before = "") =>
  Object.assign({}, ...Object.entries(tree).map(([k, v]) => (typeof v === "string" ? { [before + k]: v } : flat(v, `${before}${k}.`))));
const words = (xml) =>
  Object.fromEntries([...xml.matchAll(/<data name="(\w+)"[^>]*><value>([^<]*)<\/value>/g)].map(([, k, v]) => [k, v]));

const chinese = flat(JSON.parse(read("src/text/zh-CN.json"))), english = flat(JSON.parse(read("src/text/en.json")));
/** Without the ending for one or many. */
const base = (key) => key.replace(/_(one|other)$/, "");
const holes = (text, what) => [...new Set([...text.matchAll(what)].map((m) => m[1]))].sort();

describe("texts", () => {
  test("the pages have the same ones in both languages", () => {
    assert.deepEqual(Object.keys(chinese).filter((k) => base(k) !== k), [], "Chinese does not count this way");
    assert.deepEqual([...new Set(Object.keys(english).map(base))].sort(), Object.keys(chinese).sort());
    for (const k of Object.keys(english).filter((k) => k !== base(k)))
      assert.ok(`${base(k)}_one` in english && `${base(k)}_other` in english && !(base(k) in english), k);
  });

  test("with the same values in them", () => {
    const names = /\{\{(\w+)(?:, ?\w+)?\}\}/g;
    for (const [k, text] of Object.entries(english)) {
      const wanted = holes(chinese[base(k)], names), has = holes(text, names);
      // "1 file" may do without the number.
      assert.deepEqual(k.endsWith("_one") ? [...new Set([...has, "count"])].sort() : has, k.endsWith("_one") ? [...new Set([...wanted, "count"])].sort() : wanted, k);
    }
  });

  test("the English ones are in English", () => {
    // The names of the languages are each in their own.
    const own = Object.entries(english).filter(([, text]) => han.test(text));
    assert.deepEqual(own.map(([k]) => k), ["settings.language.chinese"]);
  });

  test("come out whole", async (t) => {
    globalThis.document ??= { documentElement: {} };
    const vite = await createServer({ root: web, configFile: false, logLevel: "error", appType: "custom", optimizeDeps: { noDiscovery: true }, server: { middlewareMode: true, ws: false, watch: null } });
    t.after(() => vite.close());
    const { language, rich, t: say } = await vite.ssrLoadModule("/src/text/index.ts");
    const { sayWhen } = await vite.ssrLoadModule("/src/memory/say.ts");
    for (const [name, all] of [["zh-CN", chinese], ["en", english]]) {
      language.value = name;
      for (const k of Object.keys(all).filter((k) => k === base(k) && !all[k].includes("{{"))) assert.equal(say(k), all[k], k);
      assert.ok(sayWhen({ names: null, keys: ["enter"] }).includes("Enter"), "a rules file may say null");
    }
    const url = { an: "element" };
    assert.deepEqual(rich("settings.privacy.quick", { to: "{{url}} $t(common.save)", url })[1], url);
    language.value = "zh-CN";
    assert.match(rich("settings.privacy.quick", { to: "DeepSeek", url })[0], /发给 DeepSeek （$/);
    assert.match(rich("settings.privacy.quick", { to: "阿里云", url })[0], /发给阿里云（$/);
  });

  test("no page says anything that is not in these files", () => {
    // What is compared with the steps the core sends, which may be in either language, and with punctuation of both kinds.
    const fine = { "steps.ts": 3, "bar/Below.tsx": 1, "memory/rules.tsx": 1 };
    const src = join(web, "src"), found = {};
    for (const f of readdirSync(src, { recursive: true, withFileTypes: true })) {
      const path = join(f.parentPath, f.name), name = relative(src, path).replaceAll("\\", "/");
      // Pages under src/dev are for whoever works on this.
      if (!f.isFile() || !/\.(tsx?|css)$/.test(name) || /^(dev|text)\//.test(name)) continue;
      const code = readFileSync(path, "utf8").replace(/("(?:[^"\\\n]|\\.)*"|`(?:[^`\\]|\\.)*`)|\/\*[^]*?\*\/|\/\/.*/g, "$1");
      const lines = code.split("\n").filter((l) => han.test(l));
      if (lines.length !== (fine[name] ?? 0)) found[name] = lines.map((l) => l.trim());
    }
    assert.deepEqual(found, {});
    for (const page of readdirSync(web).filter((f) => f.endsWith(".html") && f !== "dev.html"))
      assert.ok(!han.test(read(page).replace(/<!--[^]*?-->/g, "")), page);
  });

  test("the steps of the tour are known in both languages", () => {
    for (const [step, n] of [["点击“加”", 1], ["Click “Plus”", 1], ["点击“Plus”", 1], ["Click “加”", 1], ["Click “Equals”", 0], ["点击“等于”", 0],
      ["输入“1+2+3+”", 3], ["Type “1+2+3+”", 3], ["Read “a+b”", 0]]) assert.equal(added(step), n, step);
    assert.deepEqual(["输入“1+2…”", "Type “1+2…”", "输入“1+2”", "Type “1+2”", "Click “More…”"].map(cutShort), [true, true, false, false, false]);
    assert.deepEqual(["等画面变化", "Wait for “X” to appear", "Wait 3 s", "点击“X”", "Click “Wait”"].map(waited), [true, true, true, false, false]);
  });

  for (const part of ["Core", "Shell"])
    test(`${part} has the same ones in both languages`, () => {
      const zh = words(read("../src", part, "Texts.resx")), en = words(read("../src", part, "Texts.en.resx"));
      assert.ok(Object.keys(zh).length > 40);
      assert.deepEqual(Object.keys(en), Object.keys(zh));
      for (const [k, text] of Object.entries(en)) {
        assert.ok(text && !han.test(text), k);
        assert.deepEqual(holes(text, /\{(\d)\}/g), holes(zh[k], /\{(\d)\}/g), k);
      }
    });
});
