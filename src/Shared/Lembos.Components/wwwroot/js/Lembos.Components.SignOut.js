// Signing out forgets what a page kept in this browser for the person: the API playground's open queries and their
// variables. The browser's storage survives a sign-out, so on a shared machine the next person could read them, and
// the variables can hold names, emails or whatever was pasted in. Every such key starts with one prefix
// (PersonStorage.Prefix), so this clears them without knowing which page wrote them.
//
// On the form's submit, before the post leaves the page. A sign-out that does not pass through this form — a session
// ended from another device, or one that simply expired — leaves the keys until the next sign-out here.
(() => {
    const prefix = "lembos.person.";

    document.addEventListener("submit", event => {
        if (!(event.target instanceof HTMLFormElement) || !event.target.hasAttribute("data-sign-out"))
            return;

        try {
            for (const key of Object.keys(window.localStorage))
                if (key.startsWith(prefix))
                    window.localStorage.removeItem(key);
        } catch {
            // Storage the browser refuses was never written to either.
        }
    }, true);
})();
