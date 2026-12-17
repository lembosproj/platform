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

// Phosphor's regular glyphs, as Lembos.Components keeps them (PhosphorGlyphs): plus and x, and minus, which is plus's
// bar alone.
const GLYPHS = {
  plus: "M224,128a8,8,0,0,1-8,8H136v80a8,8,0,0,1-16,0V136H40a8,8,0,0,1,0-16h80V40a8,8,0,0,1,16,0v80h80A8,8,0,0,1,224,128Z",
  minus: "M224,128a8,8,0,0,1-8,8H40a8,8,0,0,1,0-16H216A8,8,0,0,1,224,128Z",
  close: "M205.66,194.34a8,8,0,0,1-11.32,11.32L128,139.31,61.66,205.66a8,8,0,0,1-11.32-11.32L116.69,128,50.34,61.66A8,8,0,0,1,61.66,50.34L128,116.69l66.34-66.35a8,8,0,0,1,11.32,11.32L139.31,128Z"
};

const glyph = path =>
  `<svg viewBox="0 0 256 256" width="20" height="20" fill="currentColor" aria-hidden="true"><path d="${path}"/></svg>`;

function opened(event, pre) {
  // A click inside the open viewer is the viewer's own, not a request to open it again.
  if (event.target instanceof Element && event.target.closest("dialog")) return;

  event.preventDefault();
  const viewer = viewerOf(pre);

  // Closed, the browser gives the focus back to the diagram, which then shows the keyboard's ring. Opened with the
  // pointer, the reader is not moving by keyboard, so the diagram lets the focus go again.
  viewer.openedByPointer = event.type === "click";
  viewer.showModal();
  viewer.fit();
}

function viewerOf(pre) {
  const existing = pre.querySelector(":scope > dialog");
  if (existing) return existing;

  const dialog = document.createElement("dialog");
  dialog.className = "documentation-diagram-viewer";
  dialog.setAttribute("aria-label", "Diagram");

  // The zoom at the foot of the viewer, in the middle, and the close on its own at the top right, both over the
  // drawing, as an image or a map viewer has them.
  const bar = document.createElement("div");
  bar.className = "documentation-diagram-bar";
  bar.setAttribute("role", "toolbar");
  bar.setAttribute("aria-label", "Zoom");

  const stage = document.createElement("div");
  stage.className = "documentation-diagram-stage";

  const drawing = pre.querySelector(":scope > svg").cloneNode(true);
  drawing.removeAttribute("id");
  drawing.style.maxWidth = "none";
  stage.append(drawing);

  // Scaled from the width that fits the whole drawing in the stage, by its width or its height, whichever runs out
  // first: a tall diagram fitted to the width alone overflows below.
  let scale = 1;
  const fitted = () => {
    // The stage's outer box, not its inner one, which scroll bars shrink once the drawing is zoomed past its edges.
    const style = getComputedStyle(stage);
    const box = stage.getBoundingClientRect();
    const width = box.width - parseFloat(style.paddingLeft) - parseFloat(style.paddingRight);
    const height = box.height - parseFloat(style.paddingTop) - parseFloat(style.paddingBottom);
    const view = drawing.viewBox?.baseVal;
    const ratio = view && view.width > 0 && view.height > 0 ? view.width / view.height : 1;
    return Math.max(1, Math.min(width, height * ratio));
  };
  let fit = 0;
  const show = () => {
    drawing.style.width = `${fit * scale}px`;
    requestAnimationFrame(() => stage.classList.toggle("pannable",
      stage.scrollWidth > stage.clientWidth || stage.scrollHeight > stage.clientHeight));
  };
  // Drawn as the Portal's own buttons are: round icon buttons with Phosphor's glyphs, and Fit a small text button.
  const button = (label, content, act, kind = "icon", into = bar) => {
    const b = document.createElement("button");
    b.type = "button";
    b.className = `documentation-diagram-button ${kind}`;
    b.setAttribute("aria-label", label);
    b.title = label;
    if (kind === "icon") b.innerHTML = glyph(content);
    else b.textContent = content;
    b.addEventListener("click", act);
    into.append(b);
    return b;
  };

  // Zooms to a scale keeping the point of the stage at (x, y) where it is, so what the reader looks at stays under the
  // pointer, or in the middle for the buttons.
  const zoomTo = (next, x = stage.clientWidth / 2, y = stage.clientHeight / 2) => {
    const to = Math.min(8, Math.max(0.25, next));
    const ratio = to / scale;
    const left = (stage.scrollLeft + x) * ratio - x;
    const top = (stage.scrollTop + y) * ratio - y;
    scale = to;
    show();
    stage.scrollLeft = left;
    stage.scrollTop = top;
  };

  button("Zoom out", GLYPHS.minus, () => zoomTo(scale / STEP));
  button("Fit to the window", "Fit", () => { scale = 1; show(); }, "text");
  button("Zoom in", GLYPHS.plus, () => zoomTo(scale * STEP));

  // A pinch on a trackpad, or the wheel with Ctrl or Cmd held, zooms the drawing around the pointer rather than the
  // whole page.
  stage.addEventListener("wheel", event => {
    if (!event.ctrlKey && !event.metaKey) return;

    event.preventDefault();
    const box = stage.getBoundingClientRect();
    zoomTo(scale * Math.exp(-event.deltaY / 200), event.clientX - box.left, event.clientY - box.top);
  }, { passive: false });
  const close = button("Close", GLYPHS.close, () => dialog.close(), "icon", dialog);
  close.classList.add("documentation-diagram-close");

  dialog.addEventListener("close", () => {
    if (dialog.openedByPointer) requestAnimationFrame(() => pre.blur());
  });

  // Fitted each time it opens, as the window may have changed since, and again as the window changes while it is open.
  dialog.fit = () => { scale = 1; fit = fitted(); show(); };
  const refit = () => {
    if (!dialog.open) return;
    fit = fitted();
    show();
  };
  window.addEventListener("resize", refit);

  // A drawing larger than the stage is moved by dragging it, as a map is, as well as by the scroll bars.
  stage.addEventListener("pointerdown", down => {
    if (down.button !== 0 || (stage.scrollWidth <= stage.clientWidth && stage.scrollHeight <= stage.clientHeight)) return;

    down.preventDefault();
    stage.setPointerCapture(down.pointerId);
    stage.classList.add("dragging");

    const from = { x: down.clientX, y: down.clientY, left: stage.scrollLeft, top: stage.scrollTop };
    const move = event => {
      stage.scrollLeft = from.left - (event.clientX - from.x);
      stage.scrollTop = from.top - (event.clientY - from.y);
    };
    const up = event => {
      stage.releasePointerCapture(event.pointerId);
      stage.classList.remove("dragging");
      stage.removeEventListener("pointermove", move);
      stage.removeEventListener("pointerup", up);
      stage.removeEventListener("pointercancel", up);
    };

    stage.addEventListener("pointermove", move);
    stage.addEventListener("pointerup", up);
    stage.addEventListener("pointercancel", up);
  });

  // A click on the backdrop, outside the viewer's box, closes it as Escape does.
  dialog.addEventListener("click", event => {
    if (event.target === dialog) dialog.close();
  });
  // The keys that open a diagram are the viewer's own while it is open.
  dialog.addEventListener("keydown", event => event.stopPropagation());

  dialog.prepend(stage, bar);
  pre.append(dialog);
  return dialog;
}
