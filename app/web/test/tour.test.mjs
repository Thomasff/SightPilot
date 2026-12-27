// The first steps as the bar has them, without a browser: its code is given a pretend shell to talk to.
// Run: npm test
import assert from "node:assert/strict";
import { before, beforeEach, after, describe, test } from "node:test";
import { fileURLToPath } from "node:url";
import { createServer } from "vite";

let vite, bar, example, tell;
const sent = [];

before(async () => {
  globalThis.window = Object.assign(new EventTarget(), {
    chrome: { webview: { postMessage: (m) => sent.push(m), addEventListener: (_, listener) => (tell = (data) => listener({ data })) } },
  });
  const element = () => Object.assign(new EventTarget(), { style: { setProperty() {}, removeProperty() {} }, dataset: {}, setAttribute() {}, append() {} });
  globalThis.document = Object.assign(new EventTarget(), { activeElement: null, hasFocus: () => true, createElement: element, body: element(), documentElement: element() });
  globalThis.matchMedia = () => Object.assign(new EventTarget(), { matches: false });
  vite = await createServer({ root: fileURLToPath(new URL("..", import.meta.url)), configFile: false, logLevel: "error", appType: "custom", optimizeDeps: { noDiscovery: true }, server: { middlewareMode: true, ws: false, watch: null } });
  bar = await vite.ssrLoadModule("/src/bar/state.ts");
  ({ example } = await vite.ssrLoadModule("/src/tour.ts"));
});
after(() => vite.close());

const at = (tour) => tell({ type: "settings", language: "zh-CN", settings: { tour, hints: [], welcomed: true, mic: { enabled: false } } });

describe("the example in the box", () => {
  beforeEach(() => {
    at("off");
    tell({ type: "status", status: { phase: "idle" } });
    tell({ type: "voiceModel", state: "missing", got: 0, total: 1 });
    bar.giveFocusBack();
    bar.setDraft("");
    sent.length = 0;
    at("try");
  });

  test("is there once the user has called", () => {
    bar.openBox();
    assert.equal(sent.find((m) => m.type === "settings.set").patch.tour, "say");
    at("say");
    assert.equal(bar.draft.value, example.value);
  });

  test("is there too where the box has lost the focus by then", () => {
    bar.openBox();
    bar.boxLeft();
    at("say");
    assert.equal(bar.draft.value, example.value);
    assert.deepEqual(sent.findLast((m) => m.type === "input"), { type: "input", focused: false, text: true });
  });

  test("does not take the place of the user's own words", () => {
    bar.openBox();
    bar.setDraft("打开记事本");
    bar.boxLeft();
    at("say");
    assert.equal(bar.draft.value, "打开记事本");
  });

  test("goes when the rest is skipped", () => {
    bar.openBox();
    bar.boxLeft();
    at("say");
    at("off");
    assert.equal(bar.draft.value, "");
  });
});

describe("the focus", () => {
  let focused, has;
  beforeEach(() => {
    [focused, has] = [0, true];
    globalThis.document.hasFocus = () => has;
    bar.box.current = { focus: () => focused++ };
    bar.giveFocusBack();
    bar.openBox();
  });

  test("goes back to the box when the browser moves it on as the window comes up", (t) => {
    t.mock.timers.enable({ apis: ["setTimeout"] });
    bar.boxBlurred();
    t.mock.timers.tick(100);
    assert.deepEqual([focused, bar.typing.value], [1, true]);
  });

  test("is not taken from another window", (t) => {
    t.mock.timers.enable({ apis: ["setTimeout"] });
    has = false;
    bar.boxBlurred();
    t.mock.timers.tick(100);
    assert.deepEqual([focused, bar.typing.value], [0, false]);
  });

  test("is not taken back once it was given back", (t) => {
    t.mock.timers.enable({ apis: ["setTimeout"] });
    bar.boxBlurred();
    bar.giveFocusBack();
    t.mock.timers.tick(100);
    assert.deepEqual([focused, bar.typing.value], [0, false]);
  });
});
