import { spawn } from "node:child_process";
import { createServer } from "node:net";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

export const artifacts = process.env.ARTIFACTS ?? join(dirname(fileURLToPath(import.meta.url)), "../../../.lab/frontend/artifacts");

/** A port nobody uses at the moment. */
export const freePort = async () => {
  const port = await new Promise((done, fail) => {
    const s = createServer().once("error", fail).listen(0, "localhost", () => {
      const { port } = s.address();
      s.close(() => done(String(port)));
    });
  });
  // Some, such as 1720, are refused by fetch and WebSocket whoever listens there.
  const refused = await fetch(`http://localhost:${port}`).then(() => false, (e) => e.cause?.message === "bad port");
  return refused ? freePort() : port;
};

/** Starts the server, in Chinese unless told otherwise, again on another port if somebody was faster to take the first. `log` tells all it wrote so far. */
export async function serve(args, options) {
  for (let left = 5; ; left--) {
    const port = await freePort();
    const child = spawn(join(artifacts, "bin/Serve/debug/SightPilot.Serve.exe"), [...args, "--language", "zh-CN", "--port", port], options);
    let said = "";
    for (const out of [child.stdout, child.stderr]) out.on("data", (d) => (said += d));
    const up = await new Promise((done) => (child.stdout.once("data", () => done(true)), child.once("close", () => done(false))));
    if (up) return { child, port, log: () => said };
    if (!said.includes("HttpListenerException") || !left) throw new Error("the server did not start: " + said);
  }
}
