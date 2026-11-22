// A dialog opened from inside a sheet opens over that sheet, centred on it, rather than as a second sheet.
//
// Every dialog is a sheet from the right edge (ADR017), which is right for a dialog opened from a page: it leaves
// the page in view. Opened from a sheet — a run's Cancel, from the run's own sheet — a second full-height sheet
// covers the first, and the reader confirms something they can no longer see. So the dialog is placed over the
// sheet it came from instead: compact, and centred on it. Decided here, when the dialog appears, because it is a
// fact about what is already on screen rather than about the dialog — no caller has to know it is nested.
(() => {
    // The sheets a dialog can be opened from: a dialog, a drawer sliding in from the right over the page, or a part of
    // a page that is a sheet on a smaller screen (marked `data-sheet`; the Activity tab's workflow), while it is one.
    const dialogs = ".mud-dialog-container .mud-dialog";
    const drawers = ".mud-drawer.mud-drawer-pos-right.mud-drawer-temporary.mud-drawer--open";
    const pageSheets = "[data-sheet]";

    const parents = new WeakMap();

    const visible = element => {
        const rect = element.getBoundingClientRect();
        return rect.width > 0 && rect.height > 0;
    };

    const openPageSheet = () => [...document.querySelectorAll(pageSheets)]
        .filter(sheet => visible(sheet) && getComputedStyle(sheet).position === "fixed")
        .at(-1) ?? null;

    // The topmost sheet besides the dialog's own: the newest other dialog, else an open drawer, else a page's sheet.
    function parentOf(container) {
        const others = [...document.querySelectorAll(dialogs)]
            .filter(dialog => !container.contains(dialog) && visible(dialog));

        return others.at(-1) ?? [...document.querySelectorAll(drawers)].filter(visible).at(-1) ?? openPageSheet();
    }

    function place(container) {
        const parent = parents.get(container);

        if (!parent?.isConnected) {
            container.classList.remove("dialog-over-sheet");
            return;
        }

        const rect = parent.getBoundingClientRect();
        container.style.setProperty("--over-left", `${rect.left}px`);
        container.style.setProperty("--over-top", `${rect.top}px`);
        container.style.setProperty("--over-width", `${rect.width}px`);
        container.style.setProperty("--over-height", `${rect.height}px`);
    }

    // Centred, a dialog whose content arrives after it opens grows both ways and moves. So one still reading what it
    // shows (`LoadingSkeleton` marks the wait `aria-busy`) is held back until the content is there or its outline is
    // drawn, and a moment at most, and appears once, at its own size. Held back by opacity, not visibility, so its
    // first field can still take the focus.
    const holdAtMost = 300;
    const reading = container => container.querySelector("[aria-busy='true']") !== null;

    function showOnceRead(container) {
        container.classList.add("dialog-reading");

        let timer = 0;
        const observer = new MutationObserver(() => {
            if (!reading(container))
                show();
        });
        const show = () => {
            observer.disconnect();
            clearTimeout(timer);
            container.classList.remove("dialog-reading");
        };

        if (!reading(container)) {
            show();
            return;
        }

        observer.observe(container, { childList: true, subtree: true, attributes: true, attributeFilter: ["aria-busy"] });
        timer = setTimeout(show, holdAtMost);
    }

    function opened(container) {
        const parent = parentOf(container);

        if (!parent)
            return;

        parents.set(container, parent);
        place(container);
        container.classList.add("dialog-over-sheet");
        showOnceRead(container);

        // A sheet still sliding in — a link that names the dialog opens both at once — is measured where it ends up.
        Promise.all(parent.getAnimations().map(animation => animation.finished))
            .then(() => place(container), () => place(container));
    }

    new MutationObserver(mutations => {
        for (const mutation of mutations)
            for (const node of mutation.addedNodes)
                if (node instanceof HTMLElement && node.matches(".mud-dialog-container"))
                    opened(node);
    }).observe(document.body, { childList: true, subtree: true });

    window.addEventListener("resize", () =>
        document.querySelectorAll(".mud-dialog-container.dialog-over-sheet").forEach(place));

    // Escape closes a page's sheet as it closes a dialog, by its own way back (`data-sheet-close`), so the address
    // changes as the close button would change it. A dialog open over it takes Escape first, and so does a picker open
    // in it (`data-picker`), which closes as a second press of its button would.
    document.addEventListener("keydown", event => {
        if (event.key !== "Escape" || event.defaultPrevented || document.querySelector(dialogs))
            return;

        const sheet = openPageSheet();
        const picker = sheet && [...sheet.querySelectorAll("[data-picker][aria-expanded='true']")].filter(visible).at(-1);

        (picker ?? sheet?.querySelector("[data-sheet-close]"))?.click();
    });
})();
