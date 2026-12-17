// Draws the Mermaid diagrams of a documentation page, which the Orchestrator renders as fenced code
// (<pre><code class="language-mermaid">). The page's HTML is already safe; this turns the code into a drawing.
//
// Strict, because the diagram's text comes from a team's repository: Mermaid then encodes the tags in labels,
// allows no click handlers, and a diagram's own %%{init}%% may not loosen any of the settings named in `secure`.
// A diagram that does not parse stays as the code it was, which is still readable.

import mermaid from "mermaid";

const SECURE = ["secure", "securityLevel", "startOnLoad", "maxTextSize", "maxEdges", "htmlLabels", "dompurifyConfig"];

let theme = null;
let next = 0;

function useTheme(dark) {
  const wanted = dark ? "dark" : "default";
  if (theme === wanted) return;

  mermaid.initialize({
    startOnLoad: false,
    securityLevel: "strict",
    htmlLabels: false,
    theme: wanted,
    secure: SECURE
  });
  theme = wanted;
}

async function draw(source) {
  const id = `doc-diagram-${next++}`;

  try {
    const { svg } = await mermaid.render(id, source);
    return svg;
  } catch {
    // A failed render leaves its error drawing in the body; nothing should be left behind.
    document.getElementById(id)?.remove();
    document.getElementById(`d${id}`)?.remove();
    return null;
  }
}

/**
 * Draws every Mermaid block under root, and draws again the diagrams already drawn when the theme changed.
 * Each drawing keeps its source, so a theme change needs no read.
 */
export async function drawDiagrams(root, dark) {
  if (!root) return;
  useTheme(dark);

  // Drawn inside the <pre> rather than in its place: the page is markup Blazor inserted, and Blazor removes the nodes it
  // inserted when the page changes. A <pre> replaced from here is one Blazor can no longer find, and its circuit fails.
  for (const code of root.querySelectorAll("pre > code.language-mermaid")) {
    const pre = code.parentElement;
    const source = code.textContent;
    const svg = await draw(source);
    if (!svg || !pre.isConnected) continue;

    pre.classList.add("documentation-diagram");
    pre.setAttribute("role", "button");
    pre.setAttribute("aria-label", "Diagram. Open it larger");
    pre.title = "Open larger";
    pre.tabIndex = 0;
    pre.dataset.source = source;
    pre.dataset.theme = theme;
    pre.innerHTML = svg;
    pre.addEventListener("click", event => opened(event, pre));
    pre.addEventListener("keydown", event => {
      if (event.key === "Enter" || event.key === " ") opened(event, pre);
    });
  }

  for (const figure of root.querySelectorAll("pre.documentation-diagram")) {
    if (figure.dataset.theme === theme) continue;

    const svg = await draw(figure.dataset.source ?? "");
    if (!svg) continue;

    figure.innerHTML = svg;
    figure.dataset.theme = theme;
  }
}

// ── A diagram, larger ──
//
// A native modal <dialog>, made inside the diagram's own <pre>: the browser puts it above the page, closes it on Escape
// and keeps focus in it, and Blazor, which owns the page's markup but not what is inside the <pre>, never sees it.

const STEP = 1.25;

function opened(event, pre) {
  // A click inside the open viewer is the viewer's own, not a request to open it again.
  if (event.target instanceof Element && event.target.closest("dialog")) return;

  event.preventDefault();
  viewerOf(pre).showModal();
}

function viewerOf(pre) {
  const existing = pre.querySelector(":scope > dialog");
  if (existing) return existing;

  const dialog = document.createElement("dialog");
  dialog.className = "documentation-diagram-viewer";
  dialog.setAttribute("aria-label", "Diagram");

  const bar = document.createElement("div");
  bar.className = "documentation-diagram-bar";

  const stage = document.createElement("div");
  stage.className = "documentation-diagram-stage";

  const drawing = pre.querySelector(":scope > svg").cloneNode(true);
  drawing.removeAttribute("id");
  drawing.style.maxWidth = "none";
  stage.append(drawing);

  let scale = 1;
  const show = () => { drawing.style.width = `${scale * 100}%`; };
  const button = (label, text, act) => {
    const b = document.createElement("button");
    b.type = "button";
    b.textContent = text;
    b.setAttribute("aria-label", label);
    b.title = label;
    b.addEventListener("click", act);
    bar.append(b);
    return b;
  };

  button("Zoom out", "−", () => { scale = Math.max(0.25, scale / STEP); show(); });
  button("Fit to the window", "Fit", () => { scale = 1; show(); });
  button("Zoom in", "+", () => { scale = Math.min(8, scale * STEP); show(); });
  button("Close", "✕", () => dialog.close()).classList.add("documentation-diagram-close");

  // A click on the backdrop, outside the viewer's box, closes it as Escape does.
  dialog.addEventListener("click", event => {
    if (event.target === dialog) dialog.close();
  });
  // The keys that open a diagram are the viewer's own while it is open.
  dialog.addEventListener("keydown", event => event.stopPropagation());

  dialog.append(bar, stage);
  show();
  pre.append(dialog);
  return dialog;
}
