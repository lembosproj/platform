namespace Lembos.Components.Models;

/// <summary>
/// A cookie's <see href="https://developer.mozilla.org/en-US/docs/Web/HTTP/Headers/Set-Cookie#samesitesamesite-value">
/// SameSite</see> mode. It controls whether the cookie is sent with cross-site requests, which gives some protection
/// against cross-site request forgery.
/// </summary>
public enum CookieMode
{
    /// <summary>The browser applies no same-site restrictions.</summary>
    None = 0,

    /// <summary>The browser sends the cookie with same-site requests and cross-site top-level navigations.</summary>
    Lax = 1,

    /// <summary>The browser sends the cookie only with same-site requests.</summary>
    Strict = 2
}
