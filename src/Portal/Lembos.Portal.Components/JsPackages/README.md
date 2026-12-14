# The Portal's JavaScript

Every script `wwwroot/js` serves, and where each one comes from.

```shell
npm install && npm run build
```

| Output | Version | From | Built how |
| --- | --- | --- | --- |
| `codemirror.min.js` | content hash | this directory's `src/` | bundled with esbuild, an ES module |
| `editor-chunks/*.js` | in the name | split from `codemirror.min.js` | bundled with esbuild |
| `rapidoc-min.js` | 15.0.0 | `rapidoc` | copied |
| `rapidoc-min.js.LICENSE.txt` | 15.0.0 | `rapidoc` | copied: the notices of the code RapiDoc bundles |

**RapiDoc is copied, not built.** It already publishes an optimised, self-contained browser build; re-bundling
somebody else's published build is a way to break it and gains nothing. What this directory adds for it is that its
version is *declared* — in `package.json`, reviewable in a diff — rather than being whatever was dropped into
`wwwroot` by hand and thereafter unknowable. The relations map needs no library: it is drawn as a workflow's graph
is, in Razor and a few lines of `portal.js` (ADR017).

**The editor is split.** `codemirror.min.js` is an ES module that `portal.js` imports when a page first shows an
editor. What only some editors need is a chunk it imports when one of them opens: the GraphQL language service, for
the API playground, is fetched by no other page. Each chunk is named by a hash of its content, so it is cached until
it changes, and `npm run build` removes the chunks of the build before. Published builds also carry Brotli and gzip
copies of every file, which `MapStaticAssets` serves; a development build's copies are not compressed.

**codemirror-json-schema's markdown renderer is replaced** by `src/plain-markdown.js` at build time. The library
imports markdown-it and Shiki for every validation message, and Shiki starts loading themes and a grammar as soon as
the bundle loads: about 600 KB, for a few words of text.

**The outputs are committed.** That keeps `dotnet build` the whole build and CI free of node. The price is
running `npm run build` after changing `src/` or bumping a dependency.

## Versioning

`build.mjs` writes `wwwroot/js/vendor-versions.js`, a generated map of filename to version that `portal.js`
imports and appends as `?v=` to every vendor request.

That query string is load-bearing rather than decorative. The filenames are stable by design — two call
sites name them — so a bumped dependency writes new bytes to an unchanged URL, and without a version the
update reaches whoever clears their cache and nobody else.

`codemirror.min.js` is versioned by a digest of its own contents. It tracks no upstream release — it is
whatever `src/` currently compiles to — so a digest is the only version that is true, and it changes
exactly when the bundle does.

**Upgrading a copied package is a behaviour change, not a packaging one.** Exercise what it renders — the
API explorer for RapiDoc, in light and dark — before the bump lands. RapiDoc 15 removed the colour and font
attributes and takes them as CSS tokens instead (`--background`, `--foreground`, `--font-sans`), which
`portal.js` sets from the Portal's palette.

**A Dependabot pull request for this directory builds its own bundles.** Dependabot moves `package.json` and
the lock file and nothing else. `dependabot-generated-files.yml` then runs `npm ci` and `npm run build` on the
pull request's branch and commits the outputs under `wwwroot/js` to it, as the Lembos CI app. Without that commit
the Portal would keep serving the old bundles. The pull request is still not merged by itself: upgrading a
package changes what the Portal does, so `dependabot-auto-merge.yml` leaves npm updates for a person, who tries
them as described above.

## Why a build step at all

CodeMirror 6 ships as ESM packages with no browser bundle — `codemirror` itself is a 21 KB meta-package
re-exporting `@codemirror/*`. There is nothing to vendor, so it has to be bundled.

The alternative considered was Monaco, which does ship prebuilt and needs no tooling. It was rejected on
size: the useful subset is 6 MB even after deleting the TypeScript, CSS and HTML language services, and
the trim has to be redone by hand on every upgrade because the chunk filenames are content-hashed.

## What is in the bundle, and what it costs

1.2 MB minified. The largest single contributor is not the editor:

| Part | Approx | Note |
| --- | --- | --- |
| `@codemirror/*` core, view, state, language | ~290 KB | the editor |
| `@codemirror/merge` | ~30 KB | the side-by-side diff (`createDiff`): an instance's inputs and its drift |
| Shiki + markdown-it + entities | ~420 KB | pulled in by `codemirror-json-schema` |
| `yaml` | ~100 KB | its YAML parser |
| `json-schema-library` | ~50 KB | the validator that does the actual work |
| grammars: json, yaml, xml, protobuf, graphql | ~60 KB | |

**`codemirror-json-schema` renders its diagnostics as markdown with syntax highlighting**, so it depends
on Shiki and markdown-it from the linter path — not only from the hover feature, which is not used here.
It is reachable code, so no tree-shaking removes it: `sideEffects` is undeclared and `renderMarkdown` is
called by `features/validation.js`.

That is a third of the bundle spent on formatting error text. Replacing it with a linter written directly
against `json-schema-library` would bring the bundle to roughly 450 KB, at the cost of mapping schema
errors to document positions by hand. Worth doing if the size starts to matter; not worth doing first.

## GraphQL

`src/graphql-mode.js` is a hand-written stream tokenizer rather than `cm6-graphql`, which brings the whole
`graphql` package — a parser and validator — for two read-only schema documents. It highlights and does
not validate, which is why GraphQL is offered for reading and not for editing.

## HCL

`src/hcl-mode.js` is a hand-written stream tokenizer too: no maintained CodeMirror package for HCL exists, and
what it colours is values as Terraform prints them in a plan, never modules to edit.

## Verified

Loaded in a browser against the built bundle: no console errors; YAML renders highlighted read-only with
a fold gutter and no line numbers; editable JSON renders with line numbers, a lint gutter and underlined
error ranges; and the schema linter reported both a value outside an `enum` and a misspelled property —
the two mistakes the five-row textarea used to pass to the server.
