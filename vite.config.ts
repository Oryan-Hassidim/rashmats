import { readdirSync, statSync } from "node:fs";
import { dirname, relative, resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { defineConfig } from "vite-plus";

const repoRoot = dirname(fileURLToPath(import.meta.url));
const srcDir = resolve(repoRoot, "src");
const pagesDir = resolve(srcDir, "pages");

/**
 * Discovers all MPA HTML entry points under `src/pages/<slice>/index.html`
 * alongside `src/index.html` so each vertical slice is built as a discrete entry.
 */
function discoverMpaInputs(): Record<string, string> {
  const inputs: Record<string, string> = {
    main: resolve(srcDir, "index.html"),
  };

  function walk(dir: string): void {
    for (const entry of readdirSync(dir)) {
      const fullPath = resolve(dir, entry);
      const stats = statSync(fullPath);
      if (stats.isDirectory()) {
        walk(fullPath);
      } else if (entry === "index.html") {
        const key = relative(pagesDir, dir).replace(/\\/g, "/") || "pages";
        inputs[key] = fullPath;
      }
    }
  }

  walk(pagesDir);
  return inputs;
}

export default defineConfig({
  root: srcDir,
  envDir: repoRoot,
  build: {
    outDir: resolve(srcDir, "dist"),
    emptyOutDir: true,
    rollupOptions: {
      input: discoverMpaInputs(),
    },
  },
  server: {
    port: 5173,
    proxy: {
      "/auth": "http://localhost:5000",
      "/api": "http://localhost:5000",
    },
  },
  fmt: {},
  lint: {
    ignorePatterns: ["src/dist/**", "src/bin/**", "src/obj/**"],
    jsPlugins: [{ name: "vite-plus", specifier: "vite-plus/oxlint-plugin" }],
    rules: { "vite-plus/prefer-vite-plus-imports": "error" },
    options: { typeAware: true, typeCheck: true },
  },
});
