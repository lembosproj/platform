using System.Security.Cryptography;
using Lembos.Core.Authorization;
using Lembos.Identity.Server.Configuration;
using Lembos.Identity.Server.Infrastructure.Data;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using OpenIddict.Abstractions;

namespace Lembos.Identity.Server.Tests;

/// <summary>
/// How the platform's own machines are registered: with the public half of a key, or with a secret.
/// </summary>
[TestClass]
public class DeclaredClientCredentialTests
{
    private static string PublicKeyPem()
    {
        using var rsa = RSA.Create(2048);
        return rsa.ExportSubjectPublicKeyInfoPem();
    }

    /// <summary>Production, so the development-only allowances for missing signing material stay out of the way.</summary>
    private sealed class ProductionHost : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Production;
        public string ApplicationName { get; set; } = "Lembos.Identity.Server";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private static IReadOnlyList<string> Failures(IdentityServerConfig options) =>
        [.. new IdentityServerConfigValidator(new ProductionHost()).Validate(null, options).Failures ?? []];

    // Why: this is the point of the key. A client registered from a public key is confidential — it can use
    // the client-authenticated grants — and holds no secret, so nothing in this server's store or settings
    // can be taken and used to authenticate as it.
    [TestMethod]
    public void AConfiguredPublicKey_RegistersAConfidentialClientWithNoSecret()
    {
        // Given
        var pem = PublicKeyPem();
        var application = OpenIdConnectSeeder.ApplicationFor(
            BuiltInServiceAccounts.ExecutionAgent, new OpenIdConnectApplicationConfig { PublicKey = pem });

        // When
        var descriptor = OpenIdConnectSeeder.BuildDescriptor(BuiltInServiceAccounts.ExecutionAgent.ClientId, application, []);

        // Then
        Assert.AreEqual(OpenIddictConstants.ClientTypes.Confidential, descriptor.ClientType);
        Assert.IsNull(descriptor.ClientSecret);
        Assert.IsNotNull(descriptor.JsonWebKeySet);

        using var rsa = RSA.Create();
        rsa.ImportFromPem(pem);
        Assert.AreSequenceEqual([PublicKeyThumbprint.Of(rsa)], [.. descriptor.JsonWebKeySet.Keys.Select(key => key.KeyId)]);
        Assert.Contains(OpenIddictConstants.Permissions.GrantTypes.ClientCredentials, descriptor.Permissions);
    }


    // Why: without a key, the seeder registers a public client and every token request from the Worker is
    // refused as invalid_client — which reads like a wrong credential. The validator has to say "absent". A
    // secret configured for one is never read, and silently ignoring it would let a deployment believe a
    // credential is in force that is not.
    [TestMethod]
    public void ADeclaredAccountWithNoKey_OrWithASecret_FailsValidation()
    {
        // Given
        var options = new IdentityServerConfig();
        options.OpenIdConnect.Applications[BuiltInServiceAccounts.ExecutionAgent.ClientId] = new OpenIdConnectApplicationConfig { PublicKey = PublicKeyPem() };
        options.OpenIdConnect.Applications[BuiltInServiceAccounts.DirectorySynchronizer.ClientId] =
            new OpenIdConnectApplicationConfig { PublicKey = PublicKeyPem(), Secret = "left-over" };

        // When
        var failures = Failures(options);

        // Then
        Assert.IsFalse(failures.Any(failure => failure.Contains(BuiltInServiceAccounts.ExecutionAgent.ClientId)),
            "an account with a key is fine");
        Assert.IsTrue(failures.Any(failure => failure.Contains($"{BuiltInServiceAccounts.DriftReconciler.ClientId}:PublicKey is empty")),
            string.Join("\n", failures));
        Assert.IsTrue(failures.Any(failure => failure.Contains($"{BuiltInServiceAccounts.DirectorySynchronizer.ClientId}:Secret is set")),
            string.Join("\n", failures));
    }

    // Why: a key that does not parse would reach the seeder as a cryptographic exception on startup, far from
    // the setting that caused it.
    [TestMethod]
    public void AMalformedPublicKey_FailsValidation()
    {
        // Given
        var options = new IdentityServerConfig();
        options.OpenIdConnect.Applications[BuiltInServiceAccounts.ExecutionAgent.ClientId] = new OpenIdConnectApplicationConfig { PublicKey = "not a key" };

        // When
        var failures = Failures(options);

        // Then
        Assert.IsTrue(failures.Any(failure => failure.Contains("PublicKey is not an RSA or ECDSA public key")),
            string.Join("\n", failures));
    }
}
