// Checks whose press counts on buttons that must not be pressed by mistake.
// Run: npm test
import assert from "node:assert/strict";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import { test } from "node:test";
import { createServer } from "vite";

const web = join(dirname(fileURLToPath(import.meta.url)), "..");

test("mouse, touch and pen count, what has none of them behind it does not", async (t) => {
  const vite = await createServer({ root: web, configFile: false, logLevel: "error", appType: "custom", optimizeDeps: { noDiscovery: true }, server: { middlewareMode: true, ws: false, watch: null } });
  t.after(() => vite.close());
  const { byHand } = await vite.ssrLoadModule("/src/ui/armed.ts");
  for (const pointerType of ["mouse", "touch", "pen"]) {
    assert.equal(byHand({ isTrusted: true, pointerType }), true, pointerType);
    assert.equal(byHand({ isTrusted: false, pointerType }), false, `${pointerType} from script`);
  }
  // Enter, Space and a screen reader's "press" name no pointer.
  for (const pointerType of ["", undefined, "other"]) assert.equal(byHand({ isTrusted: true, pointerType }), false, String(pointerType));
});
