// The committed bundles, driven through portal.js as the Portal's pages drive them, in headless Chromium: the code
// editor in each of its uses, and RapiDoc rendering a document. The Portal's own tests are bUnit, which runs no
// JavaScript, so without this a dependency update that breaks the editor or the OpenAPI viewer passes CI.
//
//   npm test            after npm run build, from this folder; CI runs it whenever wwwroot/js or this folder changes
//
// wwwroot/js is served at the path the Portal serves it from, so portal.js, its versioned imports and the editor's
// chunks resolve as they do in the Portal. Nothing else of the Portal runs.
import { test, before, after } from "node:test";
import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import { dirname, join, normalize, extname } from "node:path";
import { fileURLToPath } from "node:url";
import { chromium } from "playwright";

const here = dirname(fileURLToPath(import.meta.url));
const wwwroot = join(here, "..", "..", "wwwroot", "js");
const schema = join(here, "..", "..", "..", "..", "Orchestrator", "Lembos.Orchestrator.GraphQL.Client", "Public", "schema.graphql");
const origin = "http://portal.test";
const js = "/_content/Lembos.Portal.Components/js/";

const types = { ".js": "text/javascript", ".txt": "text/plain", ".graphql": "text/plain", ".html": "text/html" };

const page = `<!doctype html>
<meta charset="utf-8">
<body>
  <div id="json"></div><div id="yaml"></div><div id="query"></div><div id="diff"></div><div id="openapi"></div><div id="docs"></div><div id="page"></div>
  <script type="module">
    import * as portal from "${js}portal.js";
    window.portal = portal;
    window.ready = true;
  </script>
</body>`;

const openApi = `openapi: 3.0.3
info:
  title: Orders
  version: 1.0.0
paths:
  /orders:
    get:
      summary: List the orders
      responses:
        "200":
          description: The orders
`;

let browser;
let tab;
const errors = [];

before(async () => {
  browser = await chromium.launch();
  tab = await browser.newPage();
  tab.on("pageerror", error => errors.push(error.message));
  tab.on("console", message => message.type() === "error" && errors.push(message.text()));

  await tab.route(`${origin}/**`, async route => {
    const path = new URL(route.request().url()).pathname;

    if (path === "/") return route.fulfill({ contentType: types[".html"], body: page });
    if (path === "/schema.graphql") return route.fulfill({ contentType: types[".graphql"], body: await readFile(schema) });

    if (path.startsWith(js)) {
      const file = normalize(join(wwwroot, path.slice(js.length)));
      if (!file.startsWith(wwwroot)) return route.fulfill({ status: 404 });
      try {
        return route.fulfill({ contentType: types[extname(file)] ?? "application/octet-stream", body: await readFile(file) });
      } catch {
        return route.fulfill({ status: 404 });
      }
    }

    return route.fulfill({ status: 404 });
  });

  await tab.goto(`${origin}/`);
  await tab.waitForFunction(() => window.ready === true);
});

after(async () => {
  await browser?.close();
});

/** Creates an editor through portal.js and returns whether it said it worked. */
const editor = (id, options) => tab.evaluate(([id, options]) => window.portal.createEditor(id, options), [id, options]);

/** The number of highlighted tokens in an editor: a grammar that failed to load leaves none. */
const tokens = id => tab.locator(`#${id} .cm-content span[class]`).count();

test("the editor bundle loads and a JSON editor checks what is typed", async () => {
  assert.equal(await editor("json", { value: '{ "replicas": 2 }', contentType: "application/json", readOnly: false }), true);
  assert.ok(await tokens("json") > 0, "the JSON is not highlighted");

  await tab.evaluate(() => window.portal.setEditorValue("json", '{ "replicas": }'));
  await tab.waitForFunction(() => window.portal.editorProblems("json").length > 0, null, { timeout: 5000 });

  await tab.evaluate(() => window.portal.setEditorValue("json", '{ "replicas": 3 }'));
  await tab.waitForFunction(() => window.portal.editorProblems("json").length === 0, null, { timeout: 5000 });
  assert.equal(await tab.evaluate(() => window.portal.editorValue("json")), '{ "replicas": 3 }');
});

test("a read-only YAML document is highlighted, in the light theme and the dark one", async () => {
  assert.equal(await editor("yaml", { value: openApi, contentType: "application/yaml", readOnly: true, dark: false }), true);
  assert.ok(await tokens("yaml") > 0, "the YAML is not highlighted");

  const background = () => tab.locator("#yaml .cm-editor").evaluate(e => getComputedStyle(e).backgroundColor);
  const light = await background();
  await tab.evaluate(() => window.portal.setEditorTheme("yaml", true));
  assert.notEqual(await background(), light, "the dark theme changed nothing");
});

test("a GraphQL query is checked and completed against the schema", async () => {
  const value = "query {\n  apis(first: 5) {\n    totalCount\n  }\n}";
  assert.equal(await editor("query", { value, contentType: "application/graphql", readOnly: false, graphqlSchemaUrl: "/schema.graphql" }), true);
  assert.ok(await tokens("query") > 0, "the query is not highlighted");

  // A field the schema does not have is refused; the query as written is not.
  await tab.waitForFunction(() => window.portal.editorProblems("query").length === 0, null, { timeout: 10000 });
  await tab.evaluate(() => window.portal.setEditorValue("query", "query {\n  noSuchField\n}"));
  await tab.waitForFunction(() => window.portal.editorProblems("query").length > 0, null, { timeout: 10000 });

  // Typing inside apis(...) offers the field's own arguments, which come from the schema.
  await tab.evaluate(() => window.portal.setEditorValue("query", "query {\n  apis(\n  ) {\n    totalCount\n  }\n}"));
  await tab.locator("#query .cm-line").nth(1).click();
  await tab.keyboard.press("End");
  await tab.keyboard.type("fir");
  const options = tab.locator(".cm-tooltip-autocomplete li");
  await options.first().waitFor({ timeout: 5000 });
  assert.ok((await options.allTextContents()).some(text => text.includes("first")), "completion did not offer the argument first");
});

test("a diff of two documents is drawn", async () => {
  const drawn = await tab.evaluate(() => window.portal.createDiff("diff", {
    before: "replicas: 2\n", after: "replicas: 3\n", contentType: "application/yaml", compact: true, split: false
  }));
  assert.equal(drawn, true);
  assert.ok(await tab.locator("#diff .cm-changedLine, #diff .cm-deletedChunk").count() > 0, "the change is not marked");
});

test("RapiDoc renders an OpenAPI document", async () => {
  const result = await tab.evaluate(spec => window.portal.renderOpenApi("openapi", { spec, contentType: "application/yaml", isDark: false }), openApi);
  assert.equal(result?.ok, true, result?.message);

  // RapiDoc draws into its shadow root, a moment after the document is loaded.
  await tab.waitForFunction(() => {
    const doc = document.querySelector("#openapi rapi-doc");
    return doc?.shadowRoot?.textContent.includes("/orders") && doc.shadowRoot.textContent.includes("List the orders");
  }, null, { timeout: 10000 });
});

test("a documentation page's Mermaid blocks are drawn, strictly, and one that does not parse stays code", async () => {
  await tab.evaluate(() => {
    const block = text => {
      const pre = document.createElement("pre");
      const code = document.createElement("code");
      code.className = "language-mermaid";
      code.textContent = text;
      pre.append(code);
      return pre;
    };
    const docs = document.getElementById("docs");
    docs.append(
      block("flowchart LR\n  A[Read] --> B[Kept]"),
      block("flowchart LR\n  A[\"<img src=x onerror=window.ran=1>\"] --> B"),
      block("this is not a diagram ((("));
  });

  assert.equal(await tab.evaluate(() => window.portal.showDocumentationPage(document.getElementById("docs"), false)), true);

  assert.equal(await tab.locator("#docs pre.documentation-diagram svg").count(), 2, "the diagrams were not drawn");
  assert.equal(await tab.locator("#docs pre > code.language-mermaid").count(), 1, "the broken diagram is not kept as code");
  assert.equal(await tab.locator("#docs img").count(), 0, "a label's HTML became markup");
  assert.equal(await tab.evaluate(() => window.ran), undefined, "a label's script ran");

  // A click opens it larger, fitted to the window; zoom makes it wider, Fit puts it back, and Escape closes it.
  const diagram = tab.locator("#docs pre.documentation-diagram").first();
  await diagram.click();
  const viewer = diagram.locator("dialog.documentation-diagram-viewer");
  assert.equal(await viewer.evaluate(dialog => dialog.open), true, "the diagram did not open larger");
  const width = () => viewer.locator(".documentation-diagram-stage > svg").evaluate(svg => parseFloat(svg.style.width));
  const fitted = await width();
  assert.ok(fitted > 0, "the diagram was not fitted to the window");
  await viewer.getByRole("button", { name: "Zoom in" }).click();
  assert.ok(Math.abs(await width() - fitted * 1.25) < 1, "zooming in did not make it wider");
  await viewer.getByRole("button", { name: "Fit to the window" }).click();
  assert.ok(Math.abs(await width() - fitted) < 1, "Fit did not put it back");
  await tab.keyboard.press("Escape");
  assert.equal(await viewer.evaluate(dialog => dialog.open), false, "Escape did not close it");

  // The theme changes in place, from the source each drawing keeps.
  await tab.evaluate(() => window.portal.showDocumentationPage(document.getElementById("docs"), true));
  assert.equal(await tab.locator("#docs pre.documentation-diagram[data-theme='dark']").count(), 2);
});

test("a documentation page's code is shown in the read-only editor, highlighted by its fence's language", async () => {
  await tab.evaluate(() => {
    const block = (language, text) => {
      const pre = document.createElement("pre");
      const code = document.createElement("code");
      if (language) code.className = `language-${language}`;
      code.textContent = text;
      pre.append(code);
      return pre;
    };
    document.getElementById("page").append(
      block("yaml", "replicas: 2\nimage: order-api\n"),
      block("bash", "kubectl get pods --namespace ordering\n"),
      block(null, "plain text, no language\n"));
  });

  assert.equal(await tab.evaluate(() => window.portal.showDocumentationPage(document.getElementById("page"), false)), true);

  assert.equal(await tab.locator("#page pre.documentation-code .cm-editor").count(), 3, "the blocks are not in the editor");
  assert.ok(await tab.locator("#page pre.documentation-code").nth(0).locator(".cm-content span[class]").count() > 0,
    "the YAML is not highlighted");
  assert.ok(await tab.locator("#page pre.documentation-code").nth(1).locator(".cm-content span[class]").count() > 0,
    "the shell command is not highlighted");
  assert.equal(await tab.locator("#page .cm-gutters").count(), 0, "a snippet has a gutter");
});

test("the words a search looked for are marked on the page it opened, whole, and not in code", async () => {
  await tab.evaluate(() => {
    const page = document.createElement("div");
    page.id = "found";
    page.innerHTML = "<p>Every slot drains, and a <em>drain</em> ends.</p><p><code>drain</code></p>";
    document.body.append(page);
  });

  const marks = () => tab.locator("#found mark.documentation-found").allTextContents();

  await tab.evaluate(() => window.portal.showDocumentationPage(document.getElementById("found"), false, ["drain"], false));
  assert.deepEqual(await marks(), ["drains", "drain"]);

  // Shown again with no words, as another page is, it is left as it was written.
  await tab.evaluate(() => window.portal.showDocumentationPage(document.getElementById("found"), false, [], false));
  assert.deepEqual(await marks(), []);
  assert.equal(await tab.locator("#found p").first().innerHTML(), "Every slot drains, and a <em>drain</em> ends.");
});

test("nothing logged an error", () => {
  assert.deepEqual(errors, []);
});
