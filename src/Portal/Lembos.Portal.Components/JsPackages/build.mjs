// Builds every JavaScript asset the Portal serves, into wwwroot/js.
//
// Two bundles, one of which is not built here at all: rapidoc already publishes an optimised browser build, so
// it is copied rather than re-bundled. Re-bundling somebody else's published build is a way to break it, and
// there is nothing to gain — it is already minified and already self-contained. What this adds is that its
// version is declared in package.json rather than being whatever was dropped into wwwroot by hand, and
// knowable afterwards.
//
// The outputs are committed. That keeps `dotnet build` the whole build and CI free of node; the price is
// running `npm run build` after changing anything here or bumping a dependency.

import { build } from "esbuild";
import { createHash } from "node:crypto";
import { copyFileSync, existsSync, mkdirSync, readFileSync, readdirSync, rmSync, writeFileSync } from "node:fs";

const OUT = "../wwwroot/js";
mkdirSync(OUT, { recursive: true });

const versionOf = pkg =>
  JSON.parse(readFileSync(`node_modules/${pkg}/package.json`, "utf8")).version;

const results = [];

// ── Our own bundle ──────────────────────────────────────────────────────────────────────────────────

// An ES module, split: what only some editors need — the GraphQL language service, for the API reference's query
// console — is a chunk the editor imports when one of them opens, and every other page never downloads it. A chunk is
// named by its content's hash, so it can be cached until it changes, and the chunks of an older build are removed
// first so none is left behind.
const CHUNKS = `${OUT}/editor-chunks`;
rmSync(CHUNKS, { recursive: true, force: true });

// codemirror-json-schema renders its messages with markdown-it and Shiki, which load themes and a grammar as soon as
// the bundle does. Its validation and completion import that renderer whatever is used, so it is swapped here for
// src/plain-markdown.js, which says why.
const plainMarkdown = {
  name: "plain-markdown",
  setup(build) {
    build.onResolve({ filter: /\/utils\/markdown(\.js)?$/ }, args =>
      args.importer.includes("codemirror-json-schema")
        ? { path: new URL("./src/plain-markdown.js", import.meta.url).pathname }
        : undefined);
  }
};

const editor = await build({
  entryPoints: { "codemirror.min": "src/editor.js" },
  plugins: [plainMarkdown],
  outdir: OUT,
  chunkNames: "editor-chunks/[name]-[hash]",
  bundle: true,
  splitting: true,
  minify: true,
  format: "esm",
  target: ["es2022"],
  // The bundled packages keep no licence comments in their source, so there is nothing for esbuild to keep. Their
  // licences go in a file beside the bundle instead (below), and every file the build writes says where it is.
  legalComments: "none",
  banner: { js: "/*! Licences of the bundled code: codemirror.min.js.LICENSE.txt */" },
  metafile: true
});

// MIT and the other licences of the bundled packages require their notices to go with the code. Written from what
// esbuild actually read, so a package added or dropped changes the file by itself.
writeFileSync(`${OUT}/codemirror.min.js.LICENSE.txt`, noticesOf(editor.metafile.inputs));

// Versioned by content rather than by a number somebody remembers to raise. This bundle has no upstream
// release to track — it is whatever `src/` currently compiles to — so the only honest version is a digest
// of the thing itself, and it changes exactly when the bundle does.
const editorBytes = readFileSync(`${OUT}/codemirror.min.js`);
results.push({
  file: "codemirror.min.js",
  version: createHash("sha256").update(editorBytes).digest("hex").slice(0, 8),
  source: `codemirror ${versionOf("@codemirror/state")} + this repo`,
  bytes: editorBytes.length
});

for (const [path, output] of Object.entries(editor.metafile.outputs).filter(([path]) => path.includes("editor-chunks/"))) {
  results.push({ file: path.slice(path.indexOf("editor-chunks/")), version: "in name", source: "chunk", bytes: output.bytes, chunk: true });
}

// ── Copied, with their published versions recorded ──────────────────────────────────────────────────

/**
 * Copies a published browser build into wwwroot.
 *
 * @param {string} pkg  npm package name, for the version
 * @param {string} from path within the package
 * @param {string} to   filename under wwwroot/js
 */
function vendor(pkg, from, to) {
  copyFileSync(`node_modules/${pkg}/${from}`, `${OUT}/${to}`);

  results.push({
    file: to,
    version: versionOf(pkg),
    source: pkg,
    bytes: readFileSync(`${OUT}/${to}`).length
  });
}

// Since 15.0 the notices of the code it bundles (lit, marked, yaml and others) are a sibling file, which the
// bundle's header names. Their licences require the notices to go with the code, so the file is served beside it.
// The file lists only what RapiDoc bundles, so RapiDoc's own licence goes first.
vendor("rapidoc", "dist/rapidoc-min.js", "rapidoc-min.js");
writeFileSync(`${OUT}/rapidoc-min.js.LICENSE.txt`,
  `rapidoc ${versionOf("rapidoc")}\n${"=".repeat(`rapidoc ${versionOf("rapidoc")}`.length)}\n\n`
  + readFileSync("node_modules/rapidoc/LICENSE.txt", "utf8").trim() + "\n\n\n"
  + readFileSync("node_modules/rapidoc/dist/rapidoc-min.js.LICENSE.txt", "utf8"));

// ── Notices ─────────────────────────────────────────────────────────────────────────────────────────

/** Each package that a build read from node_modules, with its version, its declared licence and its licence text. */
function noticesOf(inputs) {
  const packages = [...new Set(Object.keys(inputs)
    .map(path => path.match(/node_modules\/((?:@[^/]+\/)?[^/]+)\//)?.[1])
    .filter(Boolean))].sort();

  const sections = packages.map(pkg => {
    const meta = JSON.parse(readFileSync(`node_modules/${pkg}/package.json`, "utf8"));
    const file = readdirSync(`node_modules/${pkg}`).find(name => /^licen[cs]e([-.][a-z]+)?(\.(md|txt))?$/i.test(name));
    const text = file && existsSync(`node_modules/${pkg}/${file}`)
      ? readFileSync(`node_modules/${pkg}/${file}`, "utf8").trim()
      : `The package ships no licence file. Its package.json declares: ${meta.license ?? "no licence"}.`;
    const title = `${pkg} ${meta.version} (${meta.license ?? "no licence declared"})`;
    return `${title}\n${"=".repeat(title.length)}\n\n${text}`;
  });

  return "Third-party software bundled in codemirror.min.js and editor-chunks/\n"
    + "Generated by JsPackages/build.mjs from the packages the bundle was built from.\n\n\n"
    + sections.join("\n\n\n") + "\n";
}

// ── The version map ─────────────────────────────────────────────────────────────────────────────────

// Generated rather than hand-kept, and imported by portal.js so every vendor request carries its version.
// Without it a bumped dependency keeps serving out of the browser cache under a filename that did not
// change — the update lands for whoever clears their cache and for nobody else.
const map = Object.fromEntries(results.filter(r => !r.chunk).map(r => [r.file, r.version]));

writeFileSync(`${OUT}/vendor-versions.js`,
  "// Generated by JsPackages/build.mjs. Do not edit — run `npm run build`.\n" +
  `export const VENDOR_VERSIONS = ${JSON.stringify(map, null, 2)};\n`);

const pad = (s, n) => String(s).padEnd(n);
console.log(`\n  ${pad("file", 48)}${pad("version", 12)}${pad("size", 10)}source`);
for (const r of results) {
  console.log(`  ${pad(r.file, 48)}${pad(r.version, 12)}${pad((r.bytes / 1024).toFixed(0) + " KB", 10)}${r.source}`);
}
console.log();
