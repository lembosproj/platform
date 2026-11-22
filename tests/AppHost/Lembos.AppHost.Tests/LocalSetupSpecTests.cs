using Lembos.AppHost.Platform;
using Lembos.AppHost.Secrets;

namespace Lembos.AppHost.Tests;

[TestClass]
public class LocalSetupSpecTests
{
    // Why: a key with no parameter is generated and then has nowhere to be written, which fails every start.
    [TestMethod]
    public void EveryKeyHasAParameterOfItsOwn()
    {
        // Given
        var options = new PlatformConfig();
        options.UserManagement.Mode = "DirectorySourced";
        options.Integrations.SignIn["GitHub"] = new SignInProvider { Enabled = true, Type = "GitHub" };
        options.Integrations.SignIn["Entra"] = new SignInProvider { Enabled = true, Type = "Entra", TenantId = "t" };

        // When
        var local = LocalSetupSpec.From(options);

        // Then
        var keys = local.Spec.Secrets.SelectMany(secret => secret switch
        {
            { KeyPair: not null } => [(secret.Name, "tls.crt"), (secret.Name, "tls.key")],
            { LocalCa: { } ca } => Issued(secret.Name, ca),
            _ => secret.Entries!.Select(entry => (secret.Name, entry.Key))
        });

        foreach (var (secret, key) in keys)
        {
            Assert.ContainsSingle(
                local.Layout.Where(entry => entry.Secret == secret && entry.Key == key),
                $"{secret}/{key} needs exactly one parameter.");
        }

        // A CA's certificate is the one value the chart keeps several copies of, so its copies share one.
        var owned = local.Layout.Where(entry => entry.Key != "ca.crt").ToList();
        Assert.HasCount(owned.Count, owned.Select(entry => entry.Parameter).Distinct());

        static IEnumerable<(string, string)> Issued(string name, Setup.LocalCaSpec ca) =>
        [
            (name, "tls.crt"), (name, "tls.key"), (name, "ca.crt"), (ca.CaSecret, "ca.crt"),
            .. ca.Client is { } client
                ? new[] { (client.Secret, "tls.crt"), (client.Secret, "tls.key"), (client.Secret, "ca.crt") }
                : []
        ];
    }

    // Why: Temporal's UI sends its client secret in Basic auth without form-encoding it. A base64 secret's '+'
    // or '/' then reaches Identity, which decodes the header as RFC 6749 requires, as another secret, and every
    // sign-in to the UI fails at the code exchange with invalid_client.
    [TestMethod]
    public void TheTemporalUiSecret_IsLettersAndDigits()
    {
        var entry = LocalSetupSpec.From(new PlatformConfig()).Spec.Secrets
            .SelectMany(secret => secret.Entries ?? [])
            .Single(entry => entry.Key == "client-secret-temporal-ui");

        Assert.AreEqual(Setup.Generator.Token, entry.Generate);
    }
}
