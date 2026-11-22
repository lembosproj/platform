using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using Aspire.Hosting;
using Lembos.AppHost.Platform;
using Lembos.AppHost.Secrets;
using Microsoft.Extensions.Configuration;

#pragma warning disable ASPIREUSERSECRETS001 // The store writes through it; see Lembos.AppHost.csproj.

namespace Lembos.AppHost.Tests;

[TestClass]
public class LocalSecretsTests
{
    private sealed class RecordingUserSecrets : IUserSecretsManager
    {
        public Dictionary<string, string> Written { get; } = new(StringComparer.Ordinal);

        public bool IsAvailable => true;

        public string FilePath => "secrets.json";

        public bool TrySetSecret(string name, string value)
        {
            Written[name] = value;
            return true;
        }

        public void GetOrSetSecret(IConfigurationManager configuration, string name, Func<string> valueGenerator) =>
            throw new NotSupportedException();

        public Task SaveStateAsync(JsonObject state, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private static async Task<RecordingUserSecrets> EnsureAsync(ConfigurationManager configuration)
    {
        var userSecrets = new RecordingUserSecrets();
        var local = LocalSetupSpec.From(new PlatformConfig());

        await LocalSecrets.EnsureAsync(new UserSecretsSecretStore(configuration, userSecrets, local.Layout), local);

        return userSecrets;
    }

    private static ConfigurationManager Configuration(params (string Parameter, string Value)[] parameters)
    {
        var configuration = new ConfigurationManager();
        configuration.AddInMemoryCollection(
            parameters.ToDictionary(entry => $"Parameters:{entry.Parameter}", string? (entry) => entry.Value));
        return configuration;
    }

    [TestMethod]
    public async Task AFreshCheckoutHasEveryParameterGeneratedAndSaved()
    {
        // Given
        var configuration = Configuration();

        // When
        var userSecrets = await EnsureAsync(configuration);

        // Then
        foreach (var parameter in LocalSetupSpec.From(new PlatformConfig()).Layout.Select(entry => entry.Parameter))
        {
            var key = $"Parameters:{parameter}";
            Assert.IsFalse(string.IsNullOrEmpty(configuration[key]), $"{parameter} was not made available.");
            Assert.AreEqual(configuration[key], userSecrets.Written[key], $"{parameter} was not saved.");
        }

        Assert.HasCount(32, Convert.FromBase64String(configuration["Parameters:portal-client-secret"]!));

        using var certificate = X509Certificate2.CreateFromPem(
            configuration["Parameters:portal-dataprotection-certificate-pem"],
            configuration["Parameters:portal-dataprotection-private-key-pem"]);
        Assert.IsTrue(certificate.HasPrivateKey);
    }

    // Why: THE rule, here as in the cluster. Regenerating a value somebody already has would sign everybody
    // out, or hand Postgres a password its persistent volume was not initialised with.
    [TestMethod]
    public async Task AValueAlreadyConfiguredIsKeptAndNotWrittenAgain()
    {
        // Given
        var configuration = Configuration(("orchestrator-client-secret", "kept"), ("postgres-password", "also-kept"));

        // When
        var userSecrets = await EnsureAsync(configuration);

        // Then
        Assert.AreEqual("kept", configuration["Parameters:orchestrator-client-secret"]);
        Assert.AreEqual("also-kept", configuration["Parameters:postgres-password"]);
        Assert.IsFalse(userSecrets.Written.ContainsKey("Parameters:orchestrator-client-secret"));
        Assert.IsFalse(userSecrets.Written.ContainsKey("Parameters:postgres-password"));
    }
}
