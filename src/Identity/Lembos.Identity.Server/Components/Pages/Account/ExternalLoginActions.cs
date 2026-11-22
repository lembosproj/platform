namespace Lembos.Identity.Server.Components.Pages.Account;

/// <summary>The <c>action</c> values the external-login page dispatches on.</summary>
/// <remarks>
/// A plain C# type rather than a constant inside <c>ExternalLogin.razor</c>, because the
/// <c>/account/perform-external-login</c> endpoint writes the value too. <c>dotnet format</c> does not run the Razor
/// source generator, so it cannot see a type the generator produces, and reports CS0103.
/// </remarks>
internal static class ExternalLoginActions
{
    /// <summary>The page is handling the provider's callback rather than starting a sign-in.</summary>
    public const string LoginCallback = "LoginCallback";
}
