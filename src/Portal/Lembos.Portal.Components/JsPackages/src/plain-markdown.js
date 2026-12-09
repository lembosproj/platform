// Stands in for codemirror-json-schema's own markdown renderer, which the build swaps out (see build.mjs).
//
// That renderer is markdown-it with Shiki for highlighting, and it starts loading Shiki's themes and a JavaScript
// grammar the moment the bundle loads: about 600 KB, for the few words of a schema's validation message or a
// property's description. Those read as well as plain text, with a `code` span kept, which is what they mostly use.
//
// The library writes the result into innerHTML, so everything is escaped before the one tag is added.

const ESCAPES = { "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" };

export function renderMarkdown(markdown) {
  return String(markdown ?? "")
    .replace(/[&<>"']/g, character => ESCAPES[character])
    .replace(/`([^`]+)`/g, "<code>$1</code>");
}
