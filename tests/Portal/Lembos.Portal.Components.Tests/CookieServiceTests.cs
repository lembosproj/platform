using Bunit;
using Lembos.Components.Services;

namespace Lembos.Portal.Components.Tests;

/// <summary>What the cookie service writes to the browser.</summary>
[TestClass]
public sealed class CookieServiceTests
{
    private const string ModulePath = "./_content/Lembos.Components/js/Lembos.Components.Cookies.js";

    // Why: a string is read back as written by GetAsync(string). Written as Base64 JSON instead, the value would come
    // back still encoded, and every reader of a plain cookie would see a different value from the one it set.
    [TestMethod]
    public async Task AStringCookie_IsWrittenAsItIs()
    {
        // Given
        using var context = new BunitContext();
        var module = context.JSInterop.SetupModule(ModulePath);
        module.SetupVoid("write", _ => true).SetVoidResult();
        await using var cookies = new JsInteropCookieService(context.JSInterop.JSRuntime);

        // When
        await cookies.SetTextAsync("theme", "dark");

        // Then
        var write = module.VerifyInvoke("write");
        Assert.AreEqual("theme", write.Arguments[0]);
        Assert.AreEqual("dark", write.Arguments[1]);
    }

    // Why: the flags cannot be set from JavaScript, so a caller that asks for them must be told, not given a cookie
    // without them. The message must not point to a render mode this service does not support.
    [TestMethod]
    public async Task AnHttpOnlyCookie_IsRefused_WithAMessageThatNamesTheReason()
    {
        // Given
        using var context = new BunitContext();
        context.JSInterop.SetupModule(ModulePath);
        await using var cookies = new JsInteropCookieService(context.JSInterop.JSRuntime);

        // When
        var refused = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => cookies.SetAsync<string>("session", "x", httpOnly: true));

        // Then
        Assert.DoesNotContain("Static SSR", refused.Message);
        Assert.Contains("JavaScript", refused.Message);
    }
}
