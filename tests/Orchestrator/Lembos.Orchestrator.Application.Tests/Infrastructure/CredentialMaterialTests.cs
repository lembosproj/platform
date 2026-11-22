using Lembos.Orchestrator.Application.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Application.Tests.Infrastructure;

/// <summary>
/// What each type of credential keeps as its secret: a token, or a private key — and nothing at all for the two that
/// prove nothing with one. The protector stores whatever this answers, so the answer has to be total.
/// </summary>
[TestClass]
public class CredentialMaterialTests
{
    /// <summary>An identity of <paramref name="type"/>, from every field any type reads — each takes its own.</summary>
    private static CredentialIdentity Identity(CredentialType type) =>
        CredentialIdentity.For(
            type,
            username: "bot",
            appId: "1",
            hostKeyFingerprint: "SHA256:+DiY3wvvV6TuJJhbpZisF/zLDA0zPMSvHdkr4UvCOqU",
            tenantId: "contoso",
            roleArn: "arn:aws:iam::123456789012:role/deployer",
            clientCertificate: "-----BEGIN CERTIFICATE-----",
            url: "https://acme.okta.com",
            host: "github.com",
            serverUrl: "https://k8s.example.test:6443");

    [TestMethod]
    [DataRow(CredentialType.HttpsToken)]
    [DataRow(CredentialType.GitLabToken)]
    [DataRow(CredentialType.OktaToken)]
    [DataRow(CredentialType.EntraApp)]
    [DataRow(CredentialType.AwsAccessKey)]
    [DataRow(CredentialType.KubeConfig)]
    [DataRow(CredentialType.KubeToken)]
    public void ATypePresentedAsAToken_KeepsItAsTheToken(CredentialType type)
    {
        // Given / When
        var material = CredentialMaterial.For(Identity(type), "  secret  ", passphrase: null);

        // Then
        Assert.AreEqual("secret", material!.Token);
        Assert.IsNull(material.PrivateKey);
    }

    [TestMethod]
    [DataRow(CredentialType.GitHubApp)]
    [DataRow(CredentialType.SshKey)]
    [DataRow(CredentialType.KubeClientCertificate)]
    public void ATypeThatSignsWithAKey_KeepsItAsThePrivateKey(CredentialType type)
    {
        // Given / When
        var material = CredentialMaterial.For(Identity(type), "-----BEGIN PRIVATE KEY-----", passphrase: null);

        // Then
        Assert.AreEqual("-----BEGIN PRIVATE KEY-----", material!.PrivateKey);
        Assert.IsNull(material.Token);
    }

    [TestMethod]
    public void AKubeconfigWithNothingInIt_IsRefusedNamingWhatIsMissing()
    {
        // Given / When
        var build = () => CredentialMaterial.For(Identity(CredentialType.KubeConfig), " ", passphrase: null);

        // Then
        var error = Assert.ThrowsExactly<OrchestratorDomainException>(build);
        Assert.Contains("needs the kubeconfig", error.Message);
    }

    [TestMethod]
    [DataRow(CredentialType.AwsRole)]
    [DataRow(CredentialType.AwsAmbient)]
    public void ATypeThatHoldsNoSecret_KeepsNothing(CredentialType type) =>
        Assert.IsNull(CredentialMaterial.For(Identity(type), secret: null, passphrase: null));

    // Why: a secret given to a type that holds none would be encrypted and stored forever — something the platform
    // never uses, kept where it can only be a liability. It is also the shape of somebody filling the wrong form.
    [TestMethod]
    public void ASecretGivenToARole_IsRefusedRatherThanStored()
    {
        // Given / When
        var build = () => CredentialMaterial.For(Identity(CredentialType.AwsRole), "AKIA…", passphrase: null);

        // Then
        var error = Assert.ThrowsExactly<OrchestratorDomainException>(build);
        Assert.Contains("holds no secret", error.Message);
    }

    // Why: the material crosses the protector as plaintext; an interpolation that printed it would put it in a log.
    [TestMethod]
    public void Material_RevealsNothingWhenPrinted() =>
        Assert.AreEqual("[protected]", $"{CredentialMaterial.For(Identity(CredentialType.AwsAccessKey), "secret", null)}");
}
