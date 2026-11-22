// Cookie access for JsInteropCookieService.
//
// This module exists so that the C# side never has to build a string of JavaScript. It used to: every
// operation was assembled as source text and handed to eval(), which meant a cookie name reached the browser
// as *code* rather than as data — and RemoveAsync interpolated the name into a quoted literal without
// escaping it, so a name containing a double quote broke out of the string. Only one caller passes a
// constant, so nothing was exploitable, but the shape was.
//
// Values arrive already URL-encoded by the caller, which is what makes assembly here safe: the encoding
// neutralises the ';' and '=' that would otherwise let a name or value forge cookie attributes.
//
// The other half of the change is the Content-Security-Policy. Dropping eval() is what let 'unsafe-eval' come
// out of script-src, and that directive is worth more than the convenience it was paying for.

export function readAll() {
    return document.cookie ?? '';
}

export function write(name, value, expires, sameSite, path) {
    let cookie = `${name}=${value}; path=${path ?? '/'}`;

    // Omitted rather than written empty when there is no expiry. An `expires=` with nothing after it is
    // ignored by the browser and yields a session cookie, which is what omitting it means anyway — but one of
    // those reads as a decision and the other as a bug.
    if (expires) {
        cookie += `; expires=${expires}`;
    }

    if (sameSite) {
        cookie += `; SameSite=${sameSite}`;
    }

    document.cookie = cookie;
}

export function remove(name) {
    document.cookie = `${name}=; expires=Thu, 01 Jan 1970 00:00:01 GMT; path=/`;
}
