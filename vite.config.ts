import { readdirSync, statSync } from "node:fs";
import { dirname, relative, resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { defineConfig, type Plugin } from "vite-plus";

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

function discoverSliceRoutes(): Set<string> {
  return new Set(
    readdirSync(pagesDir, { withFileTypes: true })
      .filter((entry) => entry.isDirectory())
      .map((entry) => entry.name),
  );
}

/**
 * Exposes `src/pages/<slice>/index.html` as `/<slice>/` directly under the domain root
 * in dev, preview, and production builds (no `/pages/` prefix in URLs).
 */
function sliceRootRoutingPlugin(): Plugin {
  const slices = discoverSliceRoutes();

  function parseSlicePath(url: string | undefined) {
    if (!url) return null;
    const [pathname = "", query] = url.split("?");
    const match = /^\/([^/]+)(\/.*)?$/.exec(pathname);
    if (!match) return null;
    const slice = match[1];
    if (!slice || !slices.has(slice)) return null;
    const rest = match[2] ?? "";
    return { slice, rest, query };
  }

  function rewriteDevUrl(url: string | undefined): string | undefined {
    const parsed = parseSlicePath(url);
    if (!parsed) return url;
    const suffix = parsed.rest === "" || parsed.rest === "/" ? "/index.html" : parsed.rest;
    const rewritten = `/pages/${parsed.slice}${suffix}`;
    return parsed.query ? `${rewritten}?${parsed.query}` : rewritten;
  }

  function rewritePreviewUrl(url: string | undefined): string | undefined {
    const parsed = parseSlicePath(url);
    if (!parsed) return url;
    if (parsed.rest !== "" && parsed.rest !== "/") return url;
    const rewritten = `/${parsed.slice}/index.html`;
    return parsed.query ? `${rewritten}?${parsed.query}` : rewritten;
  }

  return {
    name: "slice-root-routing",
    enforce: "post",
    configureServer(server) {
      server.middlewares.use((req, res, next) => {
        const parsed = parseSlicePath(req.url);
        if (parsed && parsed.rest === "") {
          const location = `/${parsed.slice}/${parsed.query ? `?${parsed.query}` : ""}`;
          res.writeHead(302, { Location: location });
          res.end();
          return;
        }
        req.url = rewriteDevUrl(req.url);
        next();
      });
    },
    configurePreviewServer(server) {
      server.middlewares.use((req, res, next) => {
        const parsed = parseSlicePath(req.url);
        if (parsed && parsed.rest === "") {
          const location = `/${parsed.slice}/${parsed.query ? `?${parsed.query}` : ""}`;
          res.writeHead(302, { Location: location });
          res.end();
          return;
        }
        req.url = rewritePreviewUrl(req.url);
        next();
      });
    },
    generateBundle(_options, bundle) {
      for (const [fileName, chunk] of Object.entries(bundle)) {
        if (chunk.type === "asset" && fileName.startsWith("pages/") && fileName.endsWith(".html")) {
          this.emitFile({
            type: "asset",
            fileName: fileName.slice("pages/".length),
            source: chunk.source,
          });
          delete bundle[fileName];
        }
      }
    },
  };
}

export default defineConfig({
  root: srcDir,
  envDir: repoRoot,
  plugins: [sliceRootRoutingPlugin()],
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
