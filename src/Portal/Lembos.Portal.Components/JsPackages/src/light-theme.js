// The editor's light theme, the counterpart of One Dark.
//
// Without one, a light page drew CodeMirror's built-in colours: names in plain black, every string in dark red, and a
// grey gutter that matched nothing on the page. These are GitHub's light colours, chosen for contrast on white: names
// orange-brown, strings navy, numbers and constants blue, what is not a value (a comment, "(sensitive value)") grey.

import { EditorView } from "@codemirror/view";
import { HighlightStyle, syntaxHighlighting } from "@codemirror/language";
import { tags as t } from "@lezer/highlight";

const text = "#1f2328";
const muted = "#6e7781";

const theme = EditorView.theme(
  {
    "&": { color: text, backgroundColor: "#ffffff" },
    ".cm-content": { caretColor: text },
    ".cm-gutters": { backgroundColor: "#f6f8fa", color: "#8c959f", borderRight: "1px solid #d0d7de" },
    ".cm-activeLineGutter": { backgroundColor: "#eaeef2" },
    ".cm-activeLine": { backgroundColor: "#f6f8fa" },
    "&.cm-focused > .cm-scroller > .cm-selectionLayer .cm-selectionBackground, .cm-selectionBackground, .cm-content ::selection":
      { backgroundColor: "#ddf4ff" },
    ".cm-foldPlaceholder": { backgroundColor: "#eaeef2", border: "none", color: muted }
  },
  { dark: false }
);

const highlighting = HighlightStyle.define([
  { tag: [t.comment, t.meta], color: muted, fontStyle: "italic" },
  { tag: [t.keyword, t.operatorKeyword, t.modifier], color: "#cf222e" },
  { tag: [t.string, t.special(t.string), t.regexp], color: "#0a3069" },
  { tag: [t.number, t.bool, t.null, t.atom], color: "#0550ae" },
  { tag: [t.propertyName, t.attributeName], color: "#953800" },
  { tag: [t.typeName, t.className, t.tagName], color: "#116329" },
  { tag: [t.variableName, t.labelName], color: "#8250df" },
  { tag: [t.operator, t.punctuation, t.separator, t.bracket], color: text },
  { tag: t.invalid, color: "#82071e" }
]);

export const lightTheme = [theme, syntaxHighlighting(highlighting)];
