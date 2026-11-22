using Microsoft.Extensions.Configuration;

namespace Lembos.AppHost.Platform;

/// <summary>The secret parameters the platform contract refers to but must never contain.</summary>
/// <remarks>
/// A secret parameter declared without a value must resolve whenever it is referenced, and on a clean checkout that
/// stops the whole app model. So these are declared only when a setting needs them, and the flag that decides is read
/// from configuration rather than being a parameter itself.
/// </remarks>
internal static class PlatformSecrets
{
    /// <summary>The bootstrap administrator's password. Always required; generated when not given.</summary>
    internal const string AdminPassword = "identity-admin-password";

    /// <summary>What an enabled <c>integrations.signIn.&lt;name&gt;</c> entry makes required.</summary>
    /// <remarks>Prefixed, so no name an operator chooses can be one of the platform's own clients' secrets.</remarks>
    internal static IReadOnlyList<(string Name, string Purpose)> SignIn(string name) =>
    [
        ($"signin-{name.ToLowerInvariant()}-client-id", $"the client id {name} issued for Identity"),
        ($"signin-{name.ToLowerInvariant()}-client-secret", $"the client secret {name} issued with it")
    ];

    /// <summary>What an enabled <c>integrations.credentials.&lt;name&gt;</c> entry makes required.</summary>
    /// <remarks>Prefixed, as a sign-in entry's are, so no name an operator chooses can be another secret's.</remarks>
    internal static (string Name, string Purpose) Credential(string name) =>
        ($"credential-{name.ToLowerInvariant()}-secret", $"the secret of the installation credential {name}");

    /// <summary>
    /// The secrets this configuration needs that a provider issues, so nothing can generate them: each enabled
    /// sign-in entry's client, and the secret of each enabled installation credential that holds one (ADR018).
    /// </summary>
    /// <remarks>
    /// One answer for the three places that ask: declaring the parameters, the validator naming a missing one, and
    /// the local setup spec keeping what <c>aspire secret set</c> put there. So none can require a secret that another
    /// does not declare.
    /// </remarks>
    internal static IEnumerable<(string Name, string Purpose, string Because)> Issued(PlatformConfig options)
    {
        foreach (var (name, entry) in options.Integrations.SignIn)
        {
            if (!entry.Enabled)
                continue;

            foreach (var (secret, purpose) in SignIn(name))
                yield return (secret, purpose, $"platform:integrations:signIn:{name} is enabled");
        }

        foreach (var (name, entry) in options.Integrations.Credentials)
        {
            if (!entry.Enabled || !entry.HoldsSecret)
                continue;

            var (secret, purpose) = Credential(name);
            yield return (secret, purpose, $"platform:integrations:credentials:{name} is declared");
        }
    }

    /// <summary>
    /// The type of the sign-in entry the directory is read through, or null when the platform reads no directory.
    /// </summary>
    internal static string? DirectoryType(PlatformConfig options) =>
        string.Equals(options.UserManagement.Mode, PlatformConfigurationValidator.DirectorySourced,
            StringComparison.OrdinalIgnoreCase)
            ? options.Integrations.FindSignIn(options.Directory.Provider)?.Value.Type
            : null;

    /// <summary>Whether a secret has been supplied.</summary>
    /// <remarks>
    /// Read from configuration rather than by resolving the parameter, because resolving a missing one is the unclear
    /// failure this check replaces.
    /// </remarks>
    internal static bool IsSet(IConfiguration configuration, string name) =>
        !string.IsNullOrWhiteSpace(configuration[$"Parameters:{name}"]);
}
