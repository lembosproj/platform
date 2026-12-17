import { VENDOR_VERSIONS } from "./vendor-versions.js";

/*
 * The Portal's browser-side interop, as one ES module.
 *
 * A module imported by the component that needs it, rather than script tags in the host document. The host
 * previously loaded a graph library and RapiDoc — about 1.2MB between them — on every page including the sign-in
 * redirect, for two components that did not exist yet. Imported here, RapiDoc is fetched the first time
 * somebody opens an API, and never on any other page.
 */

/** Vendor bundles already being loaded, keyed by src, so two components never fetch the same one twice. */
const vendorLoads = new Map();

/** Blob URLs created for inline specs, keyed by container id, so dispose can revoke them. */
const objectUrls = new Map();

/*
 * How long to wait for the specification itself.
 *
 * Generous, because the two mistakes do not cost the same: too short reports a failure for a large document
 * on a slow link that was going to arrive, and the reader has no reason to doubt it. Too long only leaves a
 * spinner up for a few more seconds.
 */
const FETCH_TIMEOUT_MS = 15_000;

/**
 * Injects a vendor bundle once and resolves when it is ready to use.
 *
 * A <script> element rather than an import(): each bundle publishes itself as a side effect — RapiDoc
 * registers a custom element, the editor assigns a global — so what matters is that it runs, once, and the
 * element gives the same load and error events for both kinds. The editor is an IIFE that has to run as a
 * classic script to reach the global scope. RapiDoc has shipped only an ES module since 10.0, and as a
 * classic script its trailing `export` is a syntax error.
 *
 * @param {string} file bundle filename under this library's js folder
 * @param {() => boolean} isReady true once the bundle's side effect has happened
 * @param {string} failure what to tell the reader if it will not load
 * @param {{ module?: boolean }} [options] module: load as an ES module rather than a classic script
 */
function loadVendor(file, isReady, failure, { module = false } = {}) {
  if (isReady()) return Promise.resolve();
  if (vendorLoads.has(file)) return vendorLoads.get(file);

  const load = new Promise((resolve, reject) => {
    const script = document.createElement("script");

    // Versioned, so a bumped dependency is actually fetched. The filename is stable by design —

    // three call sites name it — so without this a new build of the same file keeps being served

    // out of the browser cache for everyone who does not clear it.

    const version = VENDOR_VERSIONS[file];

    if (module) script.type = "module";
    script.src = `/_content/Lembos.Portal.Components/js/${file}` + (version ? `?v=${version}` : "");
    script.async = true;
    script.onload = () => resolve();
    script.onerror = () => {
      // Dropped so a later attempt can retry. A cached rejected promise turns one failed fetch — a flaky
      // network on first load — into a permanently broken feature for the life of the circuit.
      vendorLoads.delete(file);
      reject(new Error(failure));
    };
    document.head.appendChild(script);
  });

  vendorLoads.set(file, load);
  return load;
}

const loadRapiDoc = () =>
  loadVendor("rapidoc-min.js", () => !!customElements.get("rapi-doc"), "Could not load the OpenAPI renderer.",
    { module: true })
    .then(() => customElements.whenDefined("rapi-doc"));

function cssVar(name) {
  return getComputedStyle(document.documentElement).getPropertyValue(name).trim();
}

/**
 * Normalises a CSS colour to '#rrggbb'.
 *
 * MudBlazor's palette variables are emitted as `rgba(20, 20, 20, 1)`, not as hex. The version of this that
 * only understood hex therefore fell through to its fallback for every single colour — and the fallbacks
 * were a different product's palette, so the OpenAPI explorer rendered as an indigo panel in the middle of a
 * near-black page and looked like a theme that had been chosen rather than one that had failed.
 *
 * Alpha is dropped rather than honoured: RapiDoc derives its own borders and hovers from these, and a
 * translucent base makes every derived colour translucent too, so the page shows through the explorer.
 */
function toHex(raw, fallback) {
  if (!raw) return fallback;

  const value = raw.trim();

  if (value.startsWith("#")) {
    const digits = value.slice(1);

    // #rgb expands; #rrggbbaa loses its alpha.
    if (digits.length === 3) return "#" + digits.split("").map((d) => d + d).join("");
    if (digits.length >= 6) return "#" + digits.slice(0, 6);

    return fallback;
  }

  // rgb()/rgba(), comma-separated or the space-separated modern syntax.
  const channels = value.match(/-?[\d.]+%?/g);
  if (!channels || channels.length < 3) return fallback;

  const byte = (channel) => {
    const number = parseFloat(channel);
    const scaled = channel.endsWith("%") ? (number / 100) * 255 : number;

    return Math.max(0, Math.min(255, Math.round(scaled)))
      .toString(16)
      .padStart(2, "0");
  };

  return "#" + byte(channels[0]) + byte(channels[1]) + byte(channels[2]);
}

/** A palette variable as '#rrggbb'. */
function paletteColour(name, fallback) {
  return toHex(cssVar(name), fallback);
}

/**
 * Renders an OpenAPI document into a container.
 *
 * Themed from the live MudBlazor palette rather than from a fixed pair of colour sets, so the explorer
 * follows the reader's theme instead of being a light rectangle in a dark page.
 *
 * Reports whether the document actually arrived, rather than leaving that inside the renderer.
 *
 * @param {string} containerId
 * @param {{ url?: string, spec?: string, contentType?: string, isDark?: boolean }} options
 * @returns {Promise<{ok: boolean, message?: string}>} — rejects only if the bundle itself will not load.
 */
export async function renderOpenApi(containerId, options) {
  disposeOpenApi(containerId);
  await loadRapiDoc();

  const container = document.getElementById(containerId);
  if (!container) return { ok: false, message: "The document could not be rendered." };

  const dark = options.isDark === true;

  // Fallbacks only matter if a variable is missing entirely, which would mean MudBlazor had not loaded — so
  // they are plain black and white rather than a guess at this application's palette. A wrong guess is what
  // made the previous failure invisible: it looked like a deliberate theme.
  const surface = paletteColour("--mud-palette-surface", dark ? "#141414" : "#ffffff");
  const text =paletteColour("--mud-palette-text-primary", dark ? "#ededed" : "#111111");
  const muted = paletteColour("--mud-palette-text-secondary", dark ? "#a1a1a1" : "#555555");
  const primary = paletteColour("--mud-palette-primary", dark ? "#8b7cff" : "#5b46e5");

  const el = document.createElement("rapi-doc");

  el.setAttribute("render-style", "view");
  el.setAttribute("schema-style", "table");
  el.setAttribute("show-header", "false");
  el.setAttribute("show-side-nav", "false");
  el.setAttribute("show-info", "true");
  el.setAttribute("show-components", "true");
  el.setAttribute("schema-expand-level", "1");
  el.setAttribute("default-schema-tab", "schema");
  el.setAttribute("sort-endpoints-by", "method");

  /*
   * Try-it, server selection and authentication are all off. This explorer renders a contract the catalogue
   * knows about; it is not a client for the service, and offering a request button that fires from the
   * reader's browser at whatever the spec names as its server is a call nobody audited into an environment
   * nobody chose.
   */
  el.setAttribute("allow-try", "false");
  el.setAttribute("allow-server-selection", "false");
  el.setAttribute("allow-authentication", "false");

  // A hex value as the theme is the brand colour: RapiDoc 15 takes its preset names or a hex here, and turns
  // anything else, "dark" included, into its default amber preset.
  el.setAttribute("color-scheme", dark ? "dark" : "light");
  el.setAttribute("theme", primary);

  el.style.cssText = "display:flex; width:100%; min-width:0; overflow:auto;";

  /*
   * The palette goes in as RapiDoc's tokens, after cssText, which would clear them. RapiDoc mixes its cards,
   * borders, hovers, code blocks and side nav from --background and --foreground, so these few carry the
   * Portal's palette into all of them.
   */
  el.style.setProperty("--background", surface);
  el.style.setProperty("--foreground", text);
  el.style.setProperty("--muted-foreground", muted);
  el.style.setProperty("--font-sans", "'Public Sans', 'Roboto', 'Helvetica', Arial, sans-serif");
  el.style.setProperty("--font-mono", "'Roboto Mono', Consolas, Monaco, monospace");

  /*
   * The document is fetched here rather than by handing RapiDoc a spec-url.
   *
   * RapiDoc fetches it itself perfectly well, but reports failure only as a line of text inside its own
   * shadow DOM — indistinguishable, from outside, from a specification that loaded and has no endpoints. So
   * the page could say nothing useful about the commonest outcome in this Portal: a catalogued address that
   * does not resolve, or a spec host that serves no cross-origin headers. Fetching first turns both into a
   * status code or a named network error, immediately, instead of a blank frame and a guess.
   */
  let specText = options.spec;
  let contentType = options.contentType;

  /*
   * Same-origin callers only, and nothing in the Portal is one — options.spec always arrives filled, read
   * by the server. The CSP names no external host in connect-src, so a cross-origin URL here is refused
   * before the request leaves and reports itself below as an unreachable host, which is what sent the last
   * investigation to look at GitHub while GitHub was answering fine.
   */
  if (!specText && options.url) {
    try {
      const response = await fetch(options.url, {
        signal: AbortSignal.timeout(FETCH_TIMEOUT_MS),
        redirect: "follow",
      });

      if (!response.ok) {
        return {
          ok: false,
          message: `The specification host answered ${response.status} for ${options.url}.`,
        };
      }

      specText = await response.text();
      contentType = response.headers.get("content-type") || contentType;
    } catch (error) {
      /*
       * A cross-origin refusal and a hostname that does not resolve are the same TypeError here — the
       * browser deliberately withholds which, so that a page cannot use fetch to probe what exists. Saying
       * both is honest; picking one would be a guess presented as a diagnosis.
       */
      const reason =
        error?.name === "TimeoutError"
          ? "it did not respond in time"
          : "the address could not be reached, or the host does not allow cross-origin requests";

      return { ok: false, message: `The specification could not be read from ${options.url} — ${reason}.` };
    }
  }

  if (!specText) return { ok: false, message: "This version carries no specification." };

  container.appendChild(el);

  const looksJson = (contentType || "").toLowerCase().indexOf("json") !== -1 || specText.trimStart().startsWith("{");

  if (looksJson) {
    try {
      el.loadSpec(JSON.parse(specText));
      return { ok: true };
    } catch {
      // Declared or shaped as JSON and is not. Fall through and let RapiDoc's own parser decide.
    }
  }

  /*
   * YAML, or JSON that did not parse. RapiDoc has no attribute for inline text and loadSpec takes an object
   * only, so the content goes back through a blob URL.
   *
   * This used to say the blob "cannot fail" because it is same-origin and already in memory. It could: a
   * Content-Security-Policy that states no connect-src falls back to default-src, and 'self' does not cover
   * blob:, so every specification rendered as "unable to load the spec" with the reason visible only in the
   * console. The policy names blob: explicitly now.
   */
  const blobUrl = URL.createObjectURL(new Blob([specText], { type: "application/yaml" }));
  objectUrls.set(containerId, blobUrl);
  el.setAttribute("spec-url", blobUrl);

  return { ok: true };
}

/** Tears down an explorer and revokes any blob URL it was reading from. */
export function disposeOpenApi(containerId) {
  const url = objectUrls.get(containerId);
  if (url) {
    URL.revokeObjectURL(url);
    objectUrls.delete(containerId);
  }

  const container = document.getElementById(containerId);
  if (container) container.replaceChildren();
}

/**
 * Copies text to the clipboard.
 *
 * @returns {Promise<boolean>} false when the browser refused — over plain HTTP, or without permission. The
 * caller shows that rather than a success it did not verify: a copy button that reports success and copied
 * nothing sends someone to paste a digest they do not have.
 */
/**
 * Reads what a page keeps in this browser, such as the API playground's open queries. Null when there is nothing, or
 * when the browser refuses storage (a private window that allows none).
 */
export function readStored(key) {
  try {
    return window.localStorage.getItem(key);
  } catch {
    return null;
  }
}

/** Keeps text in this browser for the page. False when the browser refuses it, full or private. */
export function writeStored(key, value) {
  try {
    window.localStorage.setItem(key, value);
    return true;
  } catch {
    return false;
  }
}

export async function copyText(text) {
  try {
    await navigator.clipboard.writeText(text);
    return true;
  } catch {
    return false;
  }
}

/**
 * Fetches a text document the page wants to show as source.
 *
 * Done in the browser rather than on the server, and that is a security decision rather than a
 * convenience: the URL comes from the database and is set by whoever published the specification, so a
 * server-side fetch would let a published contract point the Portal's own process at any address it can
 * reach. In the browser the request carries the reader's network position and is bounded by CORS, which
 * is what makes an arbitrary URL safe to follow at all.
 *
 * Capped, because whatever comes back crosses the SignalR connection to the server and then comes back
 * again to be rendered. A document larger than the cap is reported as too large rather than truncated —
 * half a contract renders as a contract, and is worse than being told to open the source.
 */
export async function fetchText(url, maxBytes) {
    try {
        const response = await fetch(url, { redirect: 'follow', cache: 'no-store' });

        if (!response.ok) {
            return { ok: false, text: null, message: `The source responded ${response.status} ${response.statusText}.` };
        }

        const declared = Number(response.headers.get('content-length'));
        if (Number.isFinite(declared) && declared > maxBytes) {
            return { ok: false, text: null, message: `The document is ${Math.round(declared / 1024)} KB, larger than the ${Math.round(maxBytes / 1024)} KB this view will inline.` };
        }

        const text = await response.text();

        // Checked again after reading: a chunked response carries no content-length, so the header check
        // above cannot be relied on alone.
        if (text.length > maxBytes) {
            return { ok: false, text: null, message: `The document is larger than the ${Math.round(maxBytes / 1024)} KB this view will inline.` };
        }

        return { ok: true, text, message: null };
    } catch (error) {
        // A cross-origin refusal and an unreachable host are indistinguishable here — the browser
        // deliberately does not say which. Both are reported as "could not be read from the browser",
        // which is the honest description of what was observed.
        return { ok: false, text: null, message: `Could not be read from the browser: ${error?.message ?? 'the request failed'}.` };
    }
}

// ── The documentation's diagrams ──────────────────────────────────────────────────────────────────────

// Imported on the first page that has a diagram, as the editor is, so every other page never downloads Mermaid.
let diagramsLoad = null;

const loadDiagrams = () => {
  if (!diagramsLoad) {
    const version = VENDOR_VERSIONS["diagrams.min.js"];
    diagramsLoad = import(`/_content/Lembos.Portal.Components/js/diagrams.min.js${version ? `?v=${version}` : ""}`)
      .catch(error => {
        // Dropped so the next page can retry; the diagram stays as its code meanwhile.
        diagramsLoad = null;
        throw error;
      });
  }

  return diagramsLoad;
};

/**
 * Draws a documentation page's Mermaid blocks and shows its other code in the read-only editor, highlighted by its
 * language, and draws again what is already drawn in the other theme. Returns whether it could: a block that cannot be
 * upgraded keeps its plain code.
 */
export async function showDocumentationPage(element, dark, marked, toHeading) {
  if (!element) return true;

  markWords(element, marked ?? []);

  let drawn = true;

  if (element.querySelector("pre > code.language-mermaid, pre.documentation-diagram")) {
    try {
      const module = await loadDiagrams();
      await module.drawDiagrams(element, dark);
    } catch {
      drawn = false;
    }
  }

  const shown = (await showCode(element, dark)) && drawn;

  // Where the address points, once the diagrams and the code are drawn: scrolled to before, it would move down as they
  // took their height, and the router's own scroll ran before the page had loaded. Opened from a search, that is the
  // first word marked in the section the address names, in the middle of the view; else the section's heading.
  if (toHeading) {
    const heading = location.hash.length > 1 ? document.getElementById(decodeURIComponent(location.hash.slice(1))) : null;
    const named = heading && element.contains(heading) ? heading : null;
    const found = [...element.querySelectorAll("mark.documentation-found")]
      .find(mark => !named || named.compareDocumentPosition(mark) & Node.DOCUMENT_POSITION_FOLLOWING);

    if (found) goToFound(element, [...element.querySelectorAll("mark.documentation-found")].indexOf(found));
    else if (named) named.scrollIntoView({ block: "start" });
    else {
      // Another page opens at its top. What scrolls it is not the window the router moves to the top, so a short page
      // opened from far down a long one would show only its end, or nothing.
      const scroller = scrollerOf(element);
      const isWindow = scroller === document.scrollingElement || scroller === document.documentElement;
      if (scroller.classList.contains("documentation-reading")) scroller.scrollTop = 0;
      else if (element.getBoundingClientRect().top < (isWindow ? 0 : scroller.getBoundingClientRect().top))
        element.scrollIntoView({ block: "start" });
    }
  }

  return shown;
}

// ── The handles beside a documentation tab's page, which resize the pages on its left and its headings on its right ──

const columns = {
  pages: { key: "lembos.documentation.pagesWidth", property: "--documentation-pages-width", least: 160, most: 480, start: 240, side: "left" },
  outline: { key: "lembos.documentation.outlineWidth", property: "--documentation-outline-width", least: 160, most: 420, start: 220, side: "right" }
};

// Watched once per handle: the tab calls this on every page it shows, and a handle Blazor replaced is a new one.
export function watchSplitter(handle, body, column) {
  // A handle that is not on the page, as the headings' is for a page with none, is given as no element.
  const sizes = columns[column];
  if (!(handle instanceof Element) || !(body instanceof Element) || !sizes || handle.dataset.watched) return;
  handle.dataset.watched = "true";
  handle.setAttribute("aria-valuemin", sizes.least);
  handle.setAttribute("aria-valuemax", sizes.most);

  const set = width => {
    const kept = Math.round(Math.min(sizes.most, Math.max(sizes.least, width)));
    body.style.setProperty(sizes.property, `${kept}px`);
    handle.setAttribute("aria-valuenow", kept);
    return kept;
  };
  const keep = width => writeStored(sizes.key, String(width));

  set(Number(readStored(sizes.key)) || sizes.start);

  handle.addEventListener("pointerdown", down => {
    down.preventDefault();
    handle.setPointerCapture(down.pointerId);
    handle.classList.add("dragging");

    const box = body.getBoundingClientRect();
    const middle = handle.offsetWidth / 2;
    const move = event => set(sizes.side === "left" ? event.clientX - box.left - middle : box.right - event.clientX - middle);
    const up = event => {
      handle.releasePointerCapture(event.pointerId);
      handle.classList.remove("dragging");
      handle.removeEventListener("pointermove", move);
      handle.removeEventListener("pointerup", up);
      handle.removeEventListener("pointercancel", up);
      keep(Number(handle.getAttribute("aria-valuenow")));
    };

    handle.addEventListener("pointermove", move);
    handle.addEventListener("pointerup", up);
    handle.addEventListener("pointercancel", up);
  });

  // The keyboard's way: the arrows move the handle a little, with Shift a lot; Home and End go to the least and the
  // most. The arrow points the way the handle goes, so on the right it widens the column it points away from.
  handle.addEventListener("keydown", event => {
    const now = Number(handle.getAttribute("aria-valuenow"));
    const step = (event.shiftKey ? 64 : 16) * (sizes.side === "left" ? 1 : -1);
    const to = { ArrowLeft: now - step, ArrowRight: now + step, Home: sizes.least, End: sizes.most }[event.key];
    if (to === undefined) return;

    event.preventDefault();
    keep(set(to));
  });

  // A double click puts it back.
  handle.addEventListener("dblclick", () => keep(set(sizes.start)));
}

// ── The heading being read, marked in the page's outline as the reader scrolls ──

// What scrolls an element into view: the nearest box round it that scrolls, or the window. The page's column scrolls
// by itself on a wide, tall screen; on a short one or a phone something round it does.
function scrollerOf(element) {
  for (let box = element.parentElement; box; box = box.parentElement) {
    const overflow = getComputedStyle(box).overflowY;
    if ((overflow === "auto" || overflow === "scroll") && box.scrollHeight > box.clientHeight + 1) return box;
  }
  return document.scrollingElement ?? document.documentElement;
}

// Watched once per column: it stays while pages change in it, so the headings are looked up on each mark. The section
// being read is the last whose heading has passed the top of what scrolls the page. Only headings the outline lists
// count, as they are the ones it can mark.
export function watchOutline(reading) {
  if (!(reading instanceof Element)) return;

  // Called again for each page drawn, whose outline is new and marks nothing yet: marked now, without a scroll.
  if (reading.markOutline) {
    reading.markOutline();
    return;
  }

  let pending = false;
  const mark = () => {
    pending = false;
    const links = [...document.querySelectorAll(".documentation-outline a")];
    const ids = new Set(links.map(link => decodeURIComponent(link.hash.slice(1))).filter(id => id.length > 0));
    const article = reading.querySelector("article");
    if (!article) return;

    const headings = [...article.querySelectorAll("[id]")].filter(heading => ids.has(heading.id));
    const scroller = scrollerOf(article);
    const isWindow = scroller === document.scrollingElement || scroller === document.documentElement;
    // A heading scrolled to stops its scroll margin short of the top, clear of the app bar: still the one being read.
    const margin = headings.length > 0 ? parseFloat(getComputedStyle(headings[0]).scrollMarginTop) || 0 : 0;
    const top = (isWindow ? 0 : scroller.getBoundingClientRect().top) + margin + 24;

    // At the end of the page the last sections can never reach the top, so the last heading is the one being read.
    const atEnd = scroller.scrollTop + scroller.clientHeight >= scroller.scrollHeight - 2 && scroller.scrollTop > 0;
    const current = atEnd && headings.length > 0
      ? headings[headings.length - 1]
      : headings.filter(heading => heading.getBoundingClientRect().top <= top).pop() ?? headings[0];

    for (const link of links) {
      if (current && link.hash === `#${current.id}`) {
        if (!link.hasAttribute("aria-current")) keepInItsColumn(link);
        link.setAttribute("aria-current", "location");
      } else {
        link.removeAttribute("aria-current");
      }
    }
  };
  const later = () => {
    if (pending) return;
    pending = true;
    requestAnimationFrame(mark);
  };

  reading.markOutline = later;
  // Every scroll in the page, caught on the way down, whichever box it is in.
  document.addEventListener("scroll", later, { capture: true, passive: true });
  later();
}

// Scrolls the outline's own column just far enough to show the heading marked in it, and no other box: the page being
// read must not move under the reader.
function keepInItsColumn(link) {
  const column = link.closest(".documentation-outline-aside, .documentation-pages");
  if (!column || column.scrollHeight <= column.clientHeight) return;

  const box = column.getBoundingClientRect();
  const at = link.getBoundingClientRect();
  if (at.top < box.top) column.scrollTop -= box.top - at.top + 8;
  else if (at.bottom > box.bottom) column.scrollTop += at.bottom - box.bottom + 8;
}

// ── The words a search looked for, marked on the page it opened ──

// Marked inside the page's elements, never beside them: the page is markup Blazor placed, and it removes what it placed
// by its top-level nodes, which this leaves as they are. Code, diagrams and headings' anchors are left unmarked.
function markWords(element, words) {
  for (const mark of [...element.querySelectorAll("mark.documentation-found")]) {
    const parent = mark.parentNode;
    mark.replaceWith(...mark.childNodes);
    parent.normalize();
  }

  const terms = words.filter(word => word.length > 0).map(word => word.replace(/[.*+?^${}()|[\]\\]/g, "\\$&"));
  if (terms.length === 0) return;

  // The whole word a term begins, "drains" for "drain": the word is what a reader looks for on the page.
  const pattern = new RegExp(`((?:${terms.join("|")})[\\p{L}\\p{N}_]*)`, "giu");
  const walker = document.createTreeWalker(element, NodeFilter.SHOW_TEXT, {
    acceptNode: node =>
      node.parentElement === element || node.parentElement.closest("pre, code, svg, mark, .cm-editor")
        ? NodeFilter.FILTER_REJECT
        : NodeFilter.FILTER_ACCEPT
  });

  const found = [];
  for (let node = walker.nextNode(); node; node = walker.nextNode()) {
    pattern.lastIndex = 0;
    if (pattern.test(node.data)) found.push(node);
  }

  for (const node of found) {
    const parts = node.data.split(pattern);
    const replaced = document.createDocumentFragment();

    parts.forEach((part, index) => {
      if (part.length === 0) return;

      if (index % 2 === 1) {
        const mark = document.createElement("mark");
        mark.className = "documentation-found";
        mark.textContent = part;
        replaced.append(mark);
      } else {
        replaced.append(document.createTextNode(part));
      }
    });

    node.replaceWith(replaced);
  }
}

// The marked word at a place in the page, counted round from either end, made the current one and scrolled to the
// middle of the view. Returns where it is and how many there are, for the bar that moves between them.
export function goToFound(element, index) {
  const marks = element ? [...element.querySelectorAll("mark.documentation-found")] : [];
  if (marks.length === 0) return { index: 0, count: 0 };

  const at = ((index % marks.length) + marks.length) % marks.length;
  marks.forEach((mark, place) => mark.classList.toggle("current", place === at));
  marks[at].scrollIntoView({ block: "center" });
  return { index: at, count: marks.length };
}

// Where the current marked word is and how many there are; the first, before any is current.
export function foundOn(element) {
  const marks = element ? [...element.querySelectorAll("mark.documentation-found")] : [];
  return { index: Math.max(0, marks.findIndex(mark => mark.classList.contains("current"))), count: marks.length };
}

// ── A documentation page's code ──

// The editors made for pages of documentation. A page that changed took their hosts with it; each is let go the next
// time a page is shown, as an editor on a page that is gone holds its document for nothing.
const codeViews = new Set();
let nextCode = 0;

async function showCode(element, dark) {
  for (const id of [...codeViews]) {
    if (!document.getElementById(id)) {
      window.LembosEditor?.destroy(id);
      codeViews.delete(id);
    }
  }

  const blocks = [...element.querySelectorAll("pre > code")].filter(code => !code.classList.contains("language-mermaid"));

  for (const id of codeViews) {
    if (element.querySelector(`#${CSS.escape(id)}`)) window.LembosEditor?.setTheme(id, dark);
  }

  if (blocks.length === 0) return true;

  try {
    await loadEditor();
  } catch {
    return false;
  }

  // Shown inside the <pre> rather than in its place, as a diagram is: Blazor owns the page's markup and removes the
  // nodes it inserted when the page changes, never what is inside them.
  for (const code of blocks) {
    // A block the page dropped while the editor was loading, as when the reader opened another page, is left alone.
    const pre = code.parentElement;
    if (!pre || !element.contains(pre)) continue;
    const fence = [...code.classList].find(name => name.startsWith("language-"))?.slice("language-".length) ?? "";
    const value = code.textContent.replace(/\n$/, "");
    const host = document.createElement("div");
    host.id = `doc-code-${nextCode++}`;
    pre.classList.add("documentation-code");
    pre.replaceChildren(host);

    try {
      await window.LembosEditor.create(host.id, host, {
        value, fence, compact: true, readOnly: true, dark, label: fence ? `Code, ${fence}` : "Code"
      });
      codeViews.add(host.id);
    } catch {
      // A grammar that did not load: the block goes back to the code it was.
      pre.classList.remove("documentation-code");
      pre.replaceChildren(code);
    }
  }

  return true;
}

// ── The code editor ───────────────────────────────────────────────────────────────────────────────────

// An ES module, imported rather than added as a script tag, so the chunks it splits off (the GraphQL language service,
// for the query console) are fetched only by an editor that asks for them. Kept on window so the calls below, and a
// failed load's retry, read one place.
let editorLoad = null;

const loadEditor = () => {
  if (window.LembosEditor) return Promise.resolve();

  if (!editorLoad) {
    const version = VENDOR_VERSIONS["codemirror.min.js"];
    editorLoad = import(`/_content/Lembos.Portal.Components/js/codemirror.min.js${version ? `?v=${version}` : ""}`)
      .then(module => { window.LembosEditor = module; })
      .catch(() => {
        // Dropped so a later attempt can retry, as a vendor script's failed load is.
        editorLoad = null;
        throw new Error("Could not load the editor.");
      });
  }

  return editorLoad;
};

/**
 * Renders a document in an editor, replacing whatever the container held.
 *
 * Returns whether it worked. A false is not an error to throw: every caller has already rendered the
 * document as plain text, so a failed upgrade leaves the reader with something readable rather than with
 * nothing — which is why this reports instead of raising.
 */
export async function createEditor(containerId, options) {
  try {
    await loadEditor();
  } catch {
    return false;
  }

  const host = document.getElementById(containerId);
  if (!host) return false;

  // The change callback is handed over as a plain function so the bundle never learns about .NET.
  const onChange = options.dotNet
    ? value => options.dotNet.invokeMethodAsync("OnEditorChanged", value).catch(() => {
        // The circuit went away mid-edit. There is nothing left to report it to.
      })
    : null;

  const onRun = options.dotNet && options.runs
    ? () => options.dotNet.invokeMethodAsync("OnEditorRun").catch(() => { })
    : null;

  try {
    return await window.LembosEditor.create(containerId, host, {
      value: options.value,
      contentType: options.contentType,
      readOnly: options.readOnly,
      dark: options.dark,
      minHeight: options.minHeight,
      maxHeight: options.maxHeight,
      schema: options.schema,
      graphqlSchemaUrl: options.graphqlSchemaUrl,
      label: options.label,
      onChange,
      onRun
    });
  } catch {
    // A chunk that did not load. The caller keeps its plain field, as when the bundle itself does not load.
    return false;
  }
}

/**
 * Shows two documents side by side with what changed between them marked, replacing whatever the container held.
 * Returns whether it worked, as createEditor does: the caller already shows both as plain text.
 */
export async function createDiff(containerId, options) {
  try {
    await loadEditor();
  } catch {
    return false;
  }

  const host = document.getElementById(containerId);
  if (!host) return false;

  return window.LembosEditor.createDiff(containerId, host, {
    before: options.before,
    after: options.after,
    contentType: options.contentType,
    dark: options.dark,
    maxHeight: options.maxHeight,
    compact: options.compact,
    split: options.split
  });
}

/**
 * Saves text as a file, the way a browser saves a download.
 *
 * Through a blob rather than a data: URL, because a data: URL is capped by some browsers and a spec document
 * with a long parameter block can pass it. The URL is revoked once the click has been dispatched.
 */
export function downloadText(fileName, text, contentType) {
  const url = URL.createObjectURL(new Blob([text], { type: contentType || "text/plain" }));
  const link = document.createElement("a");
  link.href = url;
  link.download = fileName;
  document.body.appendChild(link);
  link.click();
  link.remove();
  setTimeout(() => URL.revokeObjectURL(url), 0);
}

/** Saves a file the server streamed — a zip, an image — the way downloadText saves text. */
export async function downloadFile(fileName, contentStream, contentType) {
  const content = await contentStream.arrayBuffer();
  const url = URL.createObjectURL(new Blob([content], { type: contentType || "application/octet-stream" }));
  const link = document.createElement("a");
  link.href = url;
  link.download = fileName;
  document.body.appendChild(link);
  link.click();
  link.remove();
  setTimeout(() => URL.revokeObjectURL(url), 0);
}

/** The editor's text, for a caller that reads on demand rather than binding every keystroke. */
export function editorValue(containerId) {
  return window.LembosEditor?.getValue(containerId) ?? null;
}

/** The errors currently marked, so a form can refuse before the server does. */
export function editorProblems(containerId) {
  return window.LembosEditor?.problems(containerId) ?? [];
}

/** Swaps an editor's theme without rebuilding it, so the reader keeps their place. */
export function setEditorTheme(containerId, dark) {
  window.LembosEditor?.setTheme(containerId, dark);
}

export function setEditorValue(containerId, value) {
  window.LembosEditor?.setValue(containerId, value);
}

export function disposeEditor(containerId) {
  window.LembosEditor?.destroy(containerId);
}

// ── A running log keeps to its end ──
//
// While a step runs, its log stays on its last line as lines arrive, as a terminal does. A reader who scrolls up to read
// stops it following, and scrolling back to the end follows again. Held weakly: a log Blazor removes is forgotten with it.

const followedLogs = new WeakMap();

export function followLog(element) {
    if (!element || followedLogs.has(element)) return;

    const state = { atEnd: true };
    followedLogs.set(element, state);

    element.addEventListener('scroll', () => {
        state.atEnd = element.scrollHeight - element.scrollTop - element.clientHeight < 24;
    }, { passive: true });

    new MutationObserver(() => {
        if (state.atEnd) element.scrollTop = element.scrollHeight;
    }).observe(element, { childList: true, subtree: true, characterData: true });

    element.scrollTop = element.scrollHeight;
}

// ── Flow edges ──
//
// The lines between the boxes of a graph — a workflow's, or the relations map. Blazor renders the boxes, and an
// empty <svg class="flow-edges"> inside the container; this draws a curve per edge into that svg from where the
// boxes actually are. Measured rather than worked out from a grid, because a box grows when work is added to it, a
// container's rows wrap on a narrow pane, and a graph that guessed would draw lines into the middle of the wrong box.
//
// The edges are the container's `data-flow-edges` — [[from, to, tone, label], …] — and the boxes are found by their
// `data-flow-node`. A box may carry `data-flow-anchor`, the pixels from its top a sideways line meets it at, so
// lines meet a stage at its title however tall what sits under the title grows — and a `data-flow-port="left"` or
// `"right"` inside it, the element a sideways line meets on that side, so a line ends on a stage's conditions
// whatever their width rather than at the box's edge. With `data-flow-arrows`, each line ends in an arrow at the box it
// leads to. A line with a label has it written at its middle.

const SVG_NS = 'http://www.w3.org/2000/svg';
const flows = new Map();
let flowCount = 0;

// One head per tone, named for its container: two graphs on a page each have their own, and an id is the page's.
function arrowHead(id, tone) {
    const marker = document.createElementNS(SVG_NS, 'marker');
    marker.setAttribute('id', id);
    marker.setAttribute('viewBox', '0 0 10 10');
    marker.setAttribute('refX', '10');
    marker.setAttribute('refY', '5');
    marker.setAttribute('markerWidth', '7');
    marker.setAttribute('markerHeight', '7');
    marker.setAttribute('markerUnits', 'userSpaceOnUse');
    marker.setAttribute('orient', 'auto');

    const head = document.createElementNS(SVG_NS, 'path');
    head.setAttribute('d', 'M0,1 L10,5 L0,9 z');
    head.setAttribute('class', tone ? `flow-arrow flow-arrow-${tone}` : 'flow-arrow');
    marker.appendChild(head);

    return marker;
}

function flowPoint(rect, origin, element, side) {
    const anchor = Number(element.dataset.flowAnchor);
    const left = rect.left - origin.left;
    const top = rect.top - origin.top;
    const y = Number.isFinite(anchor) && anchor > 0 ? top + Math.min(anchor, rect.height) : top + rect.height / 2;
    const port = side === 'left' || side === 'right' ? element.querySelector(`[data-flow-port="${side}"]`) : null;
    const portRect = port ? port.getBoundingClientRect() : null;

    switch (side) {
        case 'right': return { x: portRect ? portRect.right - origin.left : left + rect.width, y };
        case 'left': return { x: portRect ? portRect.left - origin.left : left, y };
        case 'bottom': return { x: left + rect.width / 2, y: top + rect.height };
        default: return { x: left + rect.width / 2, y: top };
    }
}

function drawFlow(container) {
    const state = flows.get(container);
    if (!state) return;

    const svg = container.querySelector(':scope > svg.flow-edges');
    if (!svg) return;

    let edges = [];
    try {
        edges = JSON.parse(container.dataset.flowEdges || '[]');
    } catch {
        edges = [];
    }

    // Collapsed before measuring: the svg is inside what it measures, so sized from a taller layout it would hold the
    // container at that height for ever, with a scrollbar over nothing.
    svg.setAttribute('width', 0);
    svg.setAttribute('height', 0);

    if (container.dataset.flowStacks === 'true') fitFlow(container, state);

    // Wider than its frame, a drawing is dragged as well as scrolled (panFlow); toggled, so an unchanged state is no
    // change the mutation observer would draw again for.
    container.toggleAttribute('data-draggable', container.scrollWidth - container.clientWidth > 1);

    const box = container.getBoundingClientRect();
    // Measured against the content's own origin, so a path scrolled sideways keeps its lines on its boxes.
    const origin = { left: box.left - container.scrollLeft, top: box.top - container.scrollTop };

    // As wide and tall as what scrolls where something does, else the container's own size as a share, never a pixel
    // count: the container is often a fraction of a pixel wide (a zoomed page, a sheet a share of the window), the counts
    // are rounded, and a layer that fraction too wide made the graph scroll by it, with a scrollbar under a graph that fits.
    const overflows = (scroll, client) => scroll - client > 1;
    svg.setAttribute('width', overflows(container.scrollWidth, container.clientWidth) ? container.scrollWidth : '100%');
    svg.setAttribute('height', overflows(container.scrollHeight, container.clientHeight) ? container.scrollHeight : '100%');

    const nodes = new Map();
    container.querySelectorAll('[data-flow-node]').forEach(element => nodes.set(element.dataset.flowNode, element));

    const paths = [];
    const labels = [];
    const arrows = container.dataset.flowArrows === 'true';
    const heads = new Map();
    const stacked = container.hasAttribute('data-stacked');

    // How many lines meet each box, so a stacked drawing's label sits by the end its line does not share.
    const meets = new Map();
    for (const [from, to] of edges) {
        meets.set(from, (meets.get(from) ?? 0) + 1);
        meets.set(to, (meets.get(to) ?? 0) + 1);
    }

    for (const [from, to, tone, label] of edges) {
        const source = nodes.get(from);
        const target = nodes.get(to);
        if (!source || !target) continue;

        const s = source.getBoundingClientRect();
        const t = target.getBoundingClientRect();

        let d;
        // The middle of the line, where its label goes: on a curve whose two handles mirror each other, the point
        // halfway between its ends.
        let middle;

        // Stacked, a box below another is reached downwards even where it also stands to the right of it, as a row
        // that runs past the frame's edge does.
        const below = t.top >= s.bottom - 4;

        if (t.left >= s.right - 4 && !(stacked && below)) {
            // Sideways: from the source's right edge into the target's left.
            const a = flowPoint(s, origin, source, 'right');
            const b = flowPoint(t, origin, target, 'left');
            const bend = Math.max(16, (b.x - a.x) / 2);
            d = `M${a.x},${a.y} C${a.x + bend},${a.y} ${b.x - bend},${b.y} ${b.x},${b.y}`;
            middle = { x: (a.x + b.x) / 2, y: (a.y + b.y) / 2 };
        } else if (below) {
            // Downwards: from the source's foot into the target's head.
            const a = flowPoint(s, origin, source, 'bottom');
            const b = flowPoint(t, origin, target, 'top');
            const bend = Math.max(12, (b.y - a.y) / 2);
            d = `M${a.x},${a.y} C${a.x},${a.y + bend} ${b.x},${b.y - bend} ${b.x},${b.y}`;
            // Stacked, several lines fan out of one box into a row, or into one box from a row, and their middles meet:
            // each label sits by the end its line has to itself, so labels stand as far apart as their boxes do.
            const along = !stacked || meets.get(from) === meets.get(to) ? 0.5 : meets.get(from) > meets.get(to) ? 0.75 : 0.25;
            middle = cubicPoint(a, { x: a.x, y: a.y + bend }, { x: b.x, y: b.y - bend }, b, along);
        } else {
            const a = flowPoint(s, origin, source, 'right');
            const b = flowPoint(t, origin, target, 'left');
            d = `M${a.x},${a.y} L${b.x},${b.y}`;
            middle = { x: (a.x + b.x) / 2, y: (a.y + b.y) / 2 };
        }

        if (label) {
            const text = document.createElementNS(SVG_NS, 'text');
            text.setAttribute('x', middle.x);
            text.setAttribute('y', middle.y);
            text.setAttribute('text-anchor', 'middle');
            text.setAttribute('dominant-baseline', 'middle');
            text.setAttribute('class', 'flow-label');
            text.textContent = label;
            labels.push(text);
        }

        const path = document.createElementNS(SVG_NS, 'path');
        path.setAttribute('d', d);
        path.setAttribute('class', tone ? `flow-edge flow-edge-${tone}` : 'flow-edge');

        if (arrows) {
            const id = `${state.id}-arrow${tone ? `-${tone}` : ''}`;
            if (!heads.has(id)) heads.set(id, arrowHead(id, tone));
            path.setAttribute('marker-end', `url(#${id})`);
        }

        paths.push(path);
    }

    const defs = document.createElementNS(SVG_NS, 'defs');
    defs.append(...heads.values());

    // The labels last, so no line is drawn over one.
    svg.replaceChildren(defs, ...paths, ...labels);
}

/** The point a share <code>t</code> of the way along a cubic curve from <code>p0</code> to <code>p3</code>. */
function cubicPoint(p0, p1, p2, p3, t) {
    const u = 1 - t;
    const at = (k) => u * u * u * p0[k] + 3 * u * u * t * p1[k] + 3 * u * t * t * p2[k] + t * t * t * p3[k];
    return { x: at('x'), y: at('y') };
}

/**
 * Stacks a drawing that does not fit side by side, by marking its container <code>data-stacked</code>; the caller's
 * styles say what stacking means. Measured with its lines collapsed, so they never count. Stacked, it is unstacked
 * again only once the container is as wide as the drawing needed, so it never flips back and forth at one width; a
 * drawing that changed meanwhile is measured again then, and stacked again at once if it still does not fit.
 */
function fitFlow(container, state) {
    const fits = () => container.scrollWidth - container.clientWidth <= 1;

    if (container.hasAttribute('data-stacked')) {
        if (container.clientWidth < (state.needs ?? Infinity)) return;
        container.removeAttribute('data-stacked');
    }

    if (!fits()) {
        state.needs = container.scrollWidth;
        container.setAttribute('data-stacked', '');
    }
}

function scheduleFlow(container) {
    const state = flows.get(container);
    if (!state || state.frame) return;

    state.frame = requestAnimationFrame(() => {
        state.frame = 0;
        drawFlow(container);
    });
}

export function watchFlow(container) {
    if (!container || flows.has(container)) return;

    const state = { frame: 0, id: `flow-${++flowCount}` };
    flows.set(container, state);

    state.resize = new ResizeObserver(() => scheduleFlow(container));
    state.resize.observe(container);

    // Every change under the container that is not this drawing its own lines: a box added or grown, a stage
    // that wrapped, a new set of edges.
    state.mutation = new MutationObserver(mutations => {
        const svg = container.querySelector(':scope > svg.flow-edges');

        if (mutations.some(mutation => !svg || !svg.contains(mutation.target))) {
            container.querySelectorAll('[data-flow-node]').forEach(node => state.resize.observe(node));
            scheduleFlow(container);
        }
    });
    state.mutation.observe(container, { subtree: true, childList: true, attributes: true, characterData: true });

    container.querySelectorAll('[data-flow-node]').forEach(node => state.resize.observe(node));
    panFlow(container, state);
    scheduleFlow(container);
}

/** Ends the click that ends a drag, which is no click on what the drag began on. */
function swallowClick(event) {
    event.preventDefault();
    event.stopPropagation();
}

/**
 * Lets a mouse drag a drawing wider than its frame, as a finger scrolls it: pressed on it and moved, the drawing pans
 * rather than its text being selected, and a drag that began on a card does not open the card. Only a mouse: a finger
 * and a pen scroll it themselves.
 */
function panFlow(container, state) {
    let start = null;

    state.panDown = event => {
        if (event.pointerType !== 'mouse' || event.button !== 0 || !container.hasAttribute('data-draggable')) return;
        start = { x: event.clientX, left: container.scrollLeft, moved: false };
    };

    state.panMove = event => {
        if (!start) return;

        const dx = event.clientX - start.x;
        if (!start.moved) {
            // A press that moves a few pixels is still a click.
            if (Math.abs(dx) < 4) return;
            start.moved = true;
            container.setPointerCapture(event.pointerId);
            container.classList.add('flow-panning');
        }

        container.scrollLeft = start.left - dx;
    };

    state.panUp = () => {
        if (start?.moved) {
            container.classList.remove('flow-panning');
            container.addEventListener('click', swallowClick, true);
            setTimeout(() => container.removeEventListener('click', swallowClick, true));
        }

        start = null;
    };

    // A link dragged out of the drawing would take the drag from it.
    state.panDrag = event => {
        if (container.hasAttribute('data-draggable')) event.preventDefault();
    };

    container.addEventListener('pointerdown', state.panDown);
    container.addEventListener('pointermove', state.panMove);
    container.addEventListener('pointerup', state.panUp);
    container.addEventListener('pointercancel', state.panUp);
    container.addEventListener('dragstart', state.panDrag);
}

export function unwatchFlow(container) {
    const state = flows.get(container);
    if (!state) return;

    container.removeEventListener('pointerdown', state.panDown);
    container.removeEventListener('pointermove', state.panMove);
    container.removeEventListener('pointerup', state.panUp);
    container.removeEventListener('pointercancel', state.panUp);
    container.removeEventListener('dragstart', state.panDrag);
    state.resize.disconnect();
    state.mutation.disconnect();
    if (state.frame) cancelAnimationFrame(state.frame);
    flows.delete(container);
}

/**
 * Whether a line of text is cut short: marks the box holding it with <code>data-clipped</code> while its text runs past
 * the line, so "More" is offered only for a line a reader cannot see whole. Watched as the box resizes, since a line
 * that fits a wide window is cut in a narrow one.
 */
let clips;

function markClip(text) {
    text.parentElement?.toggleAttribute('data-clipped', text.scrollWidth > text.clientWidth + 1);
}

export function watchClip(text) {
    if (!text) return;

    clips ??= new ResizeObserver(entries => entries.forEach(entry => markClip(entry.target)));
    clips.observe(text);
    markClip(text);
}

export function unwatchClip(text) {
    if (text) clips?.unobserve(text);
}

/**
 * Brings what an address named to the top of whichever box scrolls it: an input layer a version's path opened, read from
 * its head down.
 */
export function bringIntoView(selector) {
    document.querySelector(selector)?.scrollIntoView({ block: 'start', behavior: 'smooth' });
}

// Scrolls only as far as needed to show the element, for a list a reader moves through with the arrow keys.
export function keepInView(selector) {
    document.querySelector(selector)?.scrollIntoView({ block: 'nearest' });
}

// Moves focus to the page's title once a detail page has drawn it, so a screen reader announces the page that opened.
// The router's own focus (FocusOnNavigate) runs before the entity has loaded, when there is no title yet. Only when
// nothing else holds focus: a reader already typing in a field, or a dialog opened from the address, keeps it.
export function focusTitle() {
    const active = document.activeElement;
    if (active && active !== document.body) {
        return;
    }

    const title = document.querySelector('.page-header-title h1');
    if (!title) {
        return;
    }

    // A heading takes focus only with a tabindex; -1 keeps it out of the Tab order.
    if (!title.hasAttribute('tabindex')) {
        title.setAttribute('tabindex', '-1');
    }

    title.focus({ preventScroll: true });
}

// ── The bar's search, opened with Ctrl K, or Cmd K on a Mac, from anywhere in the Portal ──

const searchShortcuts = new Map();
let nextSearchShortcut = 0;

export function watchSearchShortcut(dotnet) {
  const id = ++nextSearchShortcut;
  const handler = event => {
    if ((event.metaKey || event.ctrlKey) && !event.altKey && !event.shiftKey && event.key.toLowerCase() === "k") {
      event.preventDefault();
      dotnet.invokeMethodAsync("OpenFromShortcut");
    }
  };

  document.addEventListener("keydown", handler);
  searchShortcuts.set(id, handler);
  return id;
}

export function unwatchSearchShortcut(id) {
  const handler = searchShortcuts.get(id);

  if (handler) {
    document.removeEventListener("keydown", handler);
    searchShortcuts.delete(id);
  }
}
