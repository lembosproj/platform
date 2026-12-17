// The Portal's code editor, bundled.
//
// Exposed as one small façade rather than as CodeMirror itself: composing extensions is the part that
// differs per editor, and doing it here keeps every CodeMirror import on this side of the bundle. portal.js
// then calls five functions and knows nothing about compartments or state effects.

import { EditorState, Compartment, Prec } from "@codemirror/state";
import { EditorView, keymap, lineNumbers, highlightActiveLine } from "@codemirror/view";
import { defaultKeymap, history, historyKeymap } from "@codemirror/commands";
import { StreamLanguage, foldGutter, bracketMatching, indentOnInput, syntaxHighlighting, defaultHighlightStyle } from "@codemirror/language";
import { lintGutter, linter, forEachDiagnostic } from "@codemirror/lint";
import { autocompletion, closeBrackets } from "@codemirror/autocomplete";
import { MergeView, unifiedMergeView } from "@codemirror/merge";

import { json as jsonLanguage, jsonParseLinter } from "@codemirror/lang-json";
import { yaml as yamlLanguage } from "@codemirror/lang-yaml";
import { xml as xmlLanguage } from "@codemirror/lang-xml";
import { protobuf } from "@codemirror/legacy-modes/mode/protobuf";
// The linter and completion only.
//
// Not the `jsonSchema` convenience bundle: it also wires a hover tooltip that renders schema descriptions
// as markdown with syntax highlighting, which drags in Shiki and markdown-it — 385 KB, a third of the
// bundle, to make a tooltip pretty. The validation and the keyword completion are the parts worth having.
import { jsonSchemaLinter, jsonCompletion, handleRefresh, stateExtensions } from "codemirror-json-schema";

import { graphqlMode } from "./graphql-mode.js";
import { hclMode } from "./hcl-mode.js";
import { lightTheme } from "./light-theme.js";
import { darkTheme } from "./dark-theme.js";

const views = new Map();

// Diffs apart from editors: a split diff is two editors under one handle, and every call below has to reach each of
// its editors, one or two.
const diffs = new Map();

// The theme lives in a compartment so it can be swapped without rebuilding the editor.
//
// Rebuilding is what the OpenAPI explorer does, and for a viewer that is fine. Here it would throw away
// the cursor, the selection, the scroll position and the undo history — so toggling the page theme while
// halfway through writing a schema would cost the author their place and their ability to undo back out
// of it.
const themes = new Map();

/** One Dark on a dark page; on a light one, the light theme beside it, never CodeMirror's bare defaults. */
const themeFor = dark => (dark ? darkTheme : lightTheme);

/**
 * The media types the catalog stores, mapped to the grammar that renders them.
 *
 * Matched on substrings because these arrive as real media types — `application/vnd.oai.openapi+yaml`
 * rather than `yaml` — and an exact-match table would silently fall through to plain text for every one
 * of them.
 */
function languageFor(contentType) {
  const t = (contentType || "").toLowerCase();
  if (t.includes("json")) return jsonLanguage();
  if (t.includes("yaml") || t.includes("openapi") || t.includes("asyncapi")) return yamlLanguage();
  if (t.includes("wsdl") || t.includes("xml") || t.includes("soap")) return xmlLanguage();
  if (t.includes("proto") || t.includes("grpc")) return StreamLanguage.define(protobuf);
  if (t.includes("graphql")) return StreamLanguage.define(graphqlMode);
  if (t.includes("hcl") || t.includes("terraform")) return StreamLanguage.define(hclMode);
  return [];
}

const isJson = contentType => (contentType || "").toLowerCase().includes("json");

/** A fenced block's language, as Markdown names it, by the media type the grammars above are picked by. */
const fencedTypes = {
  json: "application/json", yaml: "application/yaml", yml: "application/yaml", xml: "application/xml",
  html: "application/xml", proto: "application/proto", protobuf: "application/proto", graphql: "application/graphql",
  gql: "application/graphql", hcl: "application/hcl", terraform: "application/hcl", tf: "application/hcl"
};

/**
 * The languages a team's documentation is mostly written in, beyond the catalog's own. Each is a chunk imported the
 * first time a page shows one, so no other page downloads it.
 */
const fencedModes = {
  sh: () => import("@codemirror/legacy-modes/mode/shell").then(m => m.shell),
  bash: () => import("@codemirror/legacy-modes/mode/shell").then(m => m.shell),
  shell: () => import("@codemirror/legacy-modes/mode/shell").then(m => m.shell),
  zsh: () => import("@codemirror/legacy-modes/mode/shell").then(m => m.shell),
  console: () => import("@codemirror/legacy-modes/mode/shell").then(m => m.shell),
  dockerfile: () => import("@codemirror/legacy-modes/mode/dockerfile").then(m => m.dockerFile),
  csharp: () => import("@codemirror/legacy-modes/mode/clike").then(m => m.csharp),
  cs: () => import("@codemirror/legacy-modes/mode/clike").then(m => m.csharp),
  java: () => import("@codemirror/legacy-modes/mode/clike").then(m => m.java),
  kotlin: () => import("@codemirror/legacy-modes/mode/clike").then(m => m.kotlin),
  js: () => import("@codemirror/legacy-modes/mode/javascript").then(m => m.javascript),
  javascript: () => import("@codemirror/legacy-modes/mode/javascript").then(m => m.javascript),
  ts: () => import("@codemirror/legacy-modes/mode/javascript").then(m => m.typescript),
  typescript: () => import("@codemirror/legacy-modes/mode/javascript").then(m => m.typescript),
  python: () => import("@codemirror/legacy-modes/mode/python").then(m => m.python),
  py: () => import("@codemirror/legacy-modes/mode/python").then(m => m.python),
  go: () => import("@codemirror/legacy-modes/mode/go").then(m => m.go),
  sql: () => import("@codemirror/legacy-modes/mode/sql").then(m => m.standardSQL),
  toml: () => import("@codemirror/legacy-modes/mode/toml").then(m => m.toml),
  powershell: () => import("@codemirror/legacy-modes/mode/powershell").then(m => m.powerShell),
  ps1: () => import("@codemirror/legacy-modes/mode/powershell").then(m => m.powerShell)
};

/** The grammar for a fenced block's language; none, so plain text, for a language not listed here. */
async function fencedLanguage(fence) {
  const name = (fence || "").toLowerCase();
  if (fencedTypes[name]) return languageFor(fencedTypes[name]);
  const load = fencedModes[name];
  return load ? StreamLanguage.define(await load()) : [];
}

/**
 * Wraps a lint source so it says nothing about a document nobody has written yet.
 *
 * An empty document is not well-formed JSON and both linters are correct to say so, but "Unexpected end of
 * JSON input" against an untouched field is a complaint about the reader not having started. On the fields
 * that are genuinely optional it is worse than noise: a form that refuses while any problem is showing —
 * which is what the blueprint version dialog does — could not be submitted at all without filling in
 * schemas it describes as optional.
 *
 * Whether a blank document is allowed is the form's question, not the editor's, and the forms that require
 * one already refuse on their own. So blank is left to them, and the linter speaks only about text somebody
 * actually wrote.
 */
const unlessBlank = source => view =>
  view.state.doc.toString().trim().length === 0 ? [] : source(view);

/**
 * Creates an editor and returns its handle.
 *
 * @param {HTMLElement} host        where it goes; emptied first
 * @param {object}      options
 * @param {string}      options.value
 * @param {string}      options.contentType  media type, used to pick a grammar
 * @param {boolean}     options.readOnly
 * @param {boolean}     options.dark
 * @param {string}      options.minHeight    CSS length; never shorter than this, however short the document
 * @param {string}      options.maxHeight    CSS length; grows to the document, scrolls past this
 * @param {object}      options.schema       JSON Schema to validate against, editable JSON only
 * @param {string}      options.graphqlSchemaUrl  a GraphQL schema to complete and check a query against, editable only
 * @param {string}      options.fence        a fenced block's language, as Markdown names it, instead of the media type
 * @param {boolean}     options.compact      no line numbers and no folding: a snippet in a page of documentation
 * @param {string}      options.label        what a screen reader calls the editor
 * @param {function}    options.onRun        called on Ctrl/Cmd+Enter, editable only
 * @param {function}    options.onChange     debounced, editable only
 */
export async function create(id, host, options) {
  const readOnly = options.readOnly !== false;

  // Fetched before the old editor is taken down, so the host never shows nothing while the chunk and the schema
  // arrive. A separate chunk, so pages without a query editor never download the GraphQL language service.
  const queryLanguage = !readOnly && options.graphqlSchemaUrl
    ? await import("./graphql-support.js").then(module => module.graphqlSupport(options.graphqlSchemaUrl))
    : options.fence !== undefined
      ? await fencedLanguage(options.fence)
      : null;

  destroy(id);
  host.innerHTML = "";

  const extensions = [
    history(),
    keymap.of([...defaultKeymap, ...historyKeymap]),
    bracketMatching(),
    // Numbered whether or not it can be edited. A specification is a document people quote at each other —
    // a review, a ticket, a message asking what line 240 means — and a reader who cannot cite a line has to
    // describe its contents instead.
    // A snippet in a page of documentation is not quoted by its line, and a gutter beside three lines is clutter.
    ...(options.compact ? [] : [lineNumbers(), foldGutter()]),
    syntaxHighlighting(defaultHighlightStyle, { fallback: true }),
    queryLanguage ?? languageFor(options.contentType),
    EditorView.lineWrapping,
    EditorState.readOnly.of(readOnly),
    // Editable is separate from readOnly on purpose: an editable:false view takes no caret and cannot be
    // scrolled from the keyboard, which is the accessibility problem the plain <pre> did not have.
    EditorView.editable.of(!readOnly)
  ];

  if (!readOnly) {
    extensions.push(
      highlightActiveLine(),
      indentOnInput(),
      closeBrackets(),
      lintGutter()
    );

    // Run from the keyboard, as every query console does. Highest, so it wins over the default keymap's
    // Mod-Enter, which inserts a blank line.
    if (options.onRun) {
      extensions.push(Prec.highest(keymap.of([{ key: "Mod-Enter", run: () => { options.onRun(); return true; } }])));
    }

    const jsonSchemaDriven = isJson(options.contentType) && options.schema;

    if (isJson(options.contentType)) {
      // Well-formedness first, then the schema. Two linters rather than one because a document that is not
      // JSON at all should say so, rather than reporting every schema rule as violated at once.
      extensions.push(linter(unlessBlank(jsonParseLinter())));
    }

    if (jsonSchemaDriven) {
      extensions.push(
        stateExtensions(options.schema),
        linter(unlessBlank(jsonSchemaLinter()), { needsRefresh: handleRefresh }),
        autocompletion({ override: [jsonCompletion()] })
      );
    } else {
      extensions.push(autocompletion());
    }
  }

  const theme = new Compartment();
  extensions.push(theme.of(themeFor(options.dark)));

  // The editable area is a textbox to a screen reader, and one with no name is announced as nothing (WCAG 4.1.2).
  if (options.label)
    extensions.push(EditorView.contentAttributes.of({ "aria-label": options.label }));

  // Sized by its document between a floor and a ceiling, scrolling once it would pass the ceiling.
  //
  // Set here rather than as a height on the host element. CodeMirror lays out inside a wrapper of its own,
  // and that wrapper grows to fit the document whatever the host measures — so a host pinned to a height
  // does not contain it, it just stops describing it, and a document longer than the pin draws outside the
  // panel it belongs to. Capping the wrapper is what actually makes the overflow scroll instead of spill,
  // and leaving the host unsized is what lets the panel follow the document as folds open and close.
  //
  // The floor is what an empty editor is worth: a box one line tall reads as a text field, and an author
  // given one for a document does not know they were meant to paste a specification into it.
  const sizing = {};
  if (options.minHeight) sizing.minHeight = options.minHeight;
  if (options.maxHeight) sizing.maxHeight = options.maxHeight;

  if (Object.keys(sizing).length) {
    extensions.push(EditorView.theme({
      "&": sizing,
      ".cm-scroller": { overflow: "auto" }
    }));
  }

  if (!readOnly && options.onChange) {
    let pending = null;

    extensions.push(EditorView.updateListener.of(update => {
      if (!update.docChanged) return;

      // Debounced: every keystroke would otherwise be a round trip over the circuit.
      clearTimeout(pending);
      pending = setTimeout(() => options.onChange(update.state.doc.toString()), 250);
    }));
  }

  const view = new EditorView({
    state: EditorState.create({ doc: options.value ?? "", extensions }),
    parent: host
  });

  views.set(id, view);
  themes.set(id, theme);
  return true;
}

/**
 * A compact diff's lines marked as a unified diff marks them: "−" before a line removed, "+" before a line added, in
 * the colours the diff's head names its two sides in. The coloured bar alone left the head's "−" and "+" matching
 * nothing on the lines.
 */
const unifiedMarks = EditorView.theme({
  ".cm-line, .cm-deletedLine": { position: "relative", paddingLeft: "1.25rem" },
  // The removed lines' block pads itself too; without this they sit right of the lines added under them.
  ".cm-deletedChunk": { paddingLeft: "0" },
  ".cm-changedLine::before, .cm-deletedLine::before": { position: "absolute", left: ".375rem" },
  ".cm-changedLine::before": { content: '"+"', color: "var(--mud-palette-success)" },
  ".cm-deletedLine::before": { content: '"−"', color: "var(--mud-palette-error)" }
});

/**
 * Shows two documents, read-only, with what changed between them marked: what was applied against what is there now.
 * One column by default, what was removed shown above what replaced it; split, the two side by side. Compact, the
 * stretches that did not change are folded away, so a two-line change in a long document is read at once — unless
 * nothing changed, where folding would hide the whole document behind one line.
 *
 * @param {HTMLElement} host        where it goes; emptied first
 * @param {object}      options
 * @param {string}      options.before       the earlier document: the left side, or what was removed
 * @param {string}      options.after        the later document: the right side, or what replaced it
 * @param {string}      options.contentType  media type, used to pick a grammar
 * @param {boolean}     options.dark
 * @param {string}      options.maxHeight    CSS length; scrolls past this; none grows to the documents
 * @param {boolean}     options.compact      folds what did not change; false shows it all
 * @param {boolean}     options.split        side by side rather than in one column
 */
export function createDiff(id, host, options) {
  destroy(id);
  host.innerHTML = "";

  // One compartment for every editor: a compartment is a key, so reconfiguring it in each editor's state swaps all.
  const theme = new Compartment();
  const common = () => [
    lineNumbers(),
    syntaxHighlighting(defaultHighlightStyle, { fallback: true }),
    languageFor(options.contentType),
    EditorView.lineWrapping,
    EditorState.readOnly.of(true),
    EditorView.editable.of(false),
    theme.of(themeFor(options.dark))
  ];

  const folding = options.compact === false || (options.before ?? "") === (options.after ?? "")
    ? {}
    : { collapseUnchanged: { margin: 2, minSize: 4 } };

  if (!options.split) {
    const extensions = [
      ...common(),
      unifiedMarks,
      // No accept or reject buttons: nothing here is merged, only read.
      unifiedMergeView({ original: options.before ?? "", mergeControls: false, gutter: true, highlightChanges: true, ...folding })
    ];

    if (options.maxHeight)
      extensions.push(EditorView.theme({ "&": { maxHeight: options.maxHeight }, ".cm-scroller": { overflow: "auto" } }));

    const view = new EditorView({ state: EditorState.create({ doc: options.after ?? "", extensions }), parent: host });
    diffs.set(id, { views: [view], theme, destroy: () => view.destroy() });
    return true;
  }

  const merge = new MergeView({
    a: { doc: options.before ?? "", extensions: common() },
    b: { doc: options.after ?? "", extensions: common() },
    parent: host,
    gutter: true,
    highlightChanges: true,
    ...folding
  });

  // The merge view grows to its documents and does not scroll by itself; capped here, as an editor is.
  if (options.maxHeight) {
    merge.dom.style.maxHeight = options.maxHeight;
    merge.dom.style.overflow = "auto";
  }

  diffs.set(id, { views: [merge.a, merge.b], theme, destroy: () => merge.destroy() });
  return true;
}

/** Swaps the theme in place, keeping everything the reader was doing. */
export function setTheme(id, dark) {
  const diff = diffs.get(id);
  if (diff) {
    for (const view of diff.views)
      view.dispatch({ effects: diff.theme.reconfigure(themeFor(dark)) });
    return;
  }

  const view = views.get(id);
  const compartment = themes.get(id);
  if (!view || !compartment) return;

  view.dispatch({ effects: compartment.reconfigure(themeFor(dark)) });
}

export function getValue(id) {
  return views.get(id)?.state.doc.toString() ?? null;
}

export function setValue(id, value) {
  const view = views.get(id);
  if (!view) return;

  const current = view.state.doc.toString();
  if (current === (value ?? "")) return;

  view.dispatch({ changes: { from: 0, to: current.length, insert: value ?? "" } });
}

/** The errors currently marked, so a form can refuse before the server does. */
export function problems(id) {
  const view = views.get(id);
  if (!view) return [];

  const found = [];
  forEachDiagnostic(view.state, (d, from) => {
    if (d.severity !== "error") return;
    found.push(`Line ${view.state.doc.lineAt(from).number}: ${d.message}`);
  });

  return found;
}

export function destroy(id) {
  const diff = diffs.get(id);
  if (diff) {
    diff.destroy();
    diffs.delete(id);
  }

  const view = views.get(id);
  if (!view) return;

  view.destroy();
  views.delete(id);
  themes.delete(id);
}
