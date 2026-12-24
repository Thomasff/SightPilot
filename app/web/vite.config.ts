import preact from "@preact/preset-vite";
import { defineConfig, type Plugin } from "vite";

// Pages only ever load their own files. Left out of the dev server, which injects inline scripts.
const csp: Plugin = {
  name: "csp",
  apply: "build",
  transformIndexHtml: () => [{
    tag: "meta",
    attrs: {
      "http-equiv": "Content-Security-Policy",
      content: "default-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:;",
    },
    injectTo: "head-prepend",
  }],
};

// Set both to run beside another copy.
const port = Number(process.env.PORT ?? 5177);
const core = process.env.CORE_PORT ?? "5178";

export default defineConfig({
  cacheDir: `../../.lab/frontend/vite-${port}`,   // two copies cannot share one
  plugins: [preact(), csp],
  server: { host: "localhost", port, strictPort: true, proxy: { "/ws": { target: `ws://localhost:${core}`, ws: true } } },
  build: {
    outDir: "../../.lab/frontend/web",
    emptyOutDir: true,
    rollupOptions: { input: { bar: "bar.html", manager: "manager.html" } },
  },
});
