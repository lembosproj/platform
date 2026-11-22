using Lembos.AppHost.Platform;
using Lembos.Setup;

namespace Lembos.AppHost.Secrets;

/// <summary>
/// Makes every secret <c>aspire start</c> needs exist in user secrets, with the platform's setup tool.
/// </summary>
/// <remarks>
/// Run before any parameter is declared, so each one is an ordinary parameter with no default or generator of its
/// own: its value already exists.
/// </remarks>
internal static class LocalSecrets
{
    public static void Ensure(IDistributedApplicationBuilder builder, PlatformConfig options)
    {
        var local = LocalSetupSpec.From(options);
        var store = new UserSecretsSecretStore(builder.Configuration, builder.UserSecretsManager, local.Layout);

        // Synchronous at the call site, like the rest of the model's construction; the store never awaits I/O.
        EnsureAsync(store, local).GetAwaiter().GetResult();
    }

    internal static Task EnsureAsync(ISecretStore store, LocalSetupSpec local) =>
        new SecretReconciler(store).ApplyAsync(local.Spec, CancellationToken.None);
}
