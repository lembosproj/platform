// The editor's dark theme: One Dark's editor, with its highlight style restated so that every colour reads at 4.5:1 on
// the editor's backgrounds, the active line and the tooltips included (WCAG 1.4.3). Three of One Dark's own fall short:
// keywords (#c678dd, 4.43:1 on the active line), names and properties (#e06c75, 4.08:1) and comments (#7d8799,
// 3.60:1). Each is brightened only as far as it needs; the rest are One Dark's.

import { HighlightStyle, syntaxHighlighting } from "@codemirror/language";
import { oneDarkTheme } from "@codemirror/theme-one-dark";
import { tags as t } from "@lezer/highlight";

const chalky = "#e5c07b", coral = "#ea8b93", cyan = "#56b6c2", invalid = "#ffffff";
const ivory = "#abb2bf", stone = "#9aa4b5", malibu = "#61afef", sage = "#98c379";
const whiskey = "#d19a66", violet = "#d394e6";

const highlighting = HighlightStyle.define([
  { tag: t.keyword, color: violet },
  { tag: [t.name, t.deleted, t.character, t.propertyName, t.macroName], color: coral },
  { tag: [t.function(t.variableName), t.labelName], color: malibu },
  { tag: [t.color, t.constant(t.name), t.standard(t.name)], color: whiskey },
  { tag: [t.definition(t.name), t.separator], color: ivory },
  { tag: [t.typeName, t.className, t.number, t.changed, t.annotation, t.modifier, t.self, t.namespace], color: chalky },
  { tag: [t.operator, t.operatorKeyword, t.url, t.escape, t.regexp, t.link, t.special(t.string)], color: cyan },
  { tag: [t.meta, t.comment], color: stone },
  { tag: t.strong, fontWeight: "bold" },
  { tag: t.emphasis, fontStyle: "italic" },
  { tag: t.strikethrough, textDecoration: "line-through" },
  { tag: t.link, color: stone, textDecoration: "underline" },
  { tag: t.heading, fontWeight: "bold", color: coral },
  { tag: [t.atom, t.bool, t.special(t.variableName)], color: whiskey },
  { tag: [t.processingInstruction, t.string, t.inserted], color: sage },
  { tag: t.invalid, color: invalid }
]);

export const darkTheme = [oneDarkTheme, syntaxHighlighting(highlighting)];
