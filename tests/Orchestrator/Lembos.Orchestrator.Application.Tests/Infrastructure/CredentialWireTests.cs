using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Infrastructure.Credentials;
using Lembos.Orchestrator.Application.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Application.Validation;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Application.Tests.Infrastructure;

/// <summary>
/// A credential and a target's connection on the way in: one member per type, each with that type's own fields — and,
/// for a credential, the secret it proves them with.
/// </summary>
[TestClass]
public sealed class CredentialWireTests
{
    private const string GitHubHostKey = "SHA256:+DiY3wvvV6TuJJhbpZisF/zLDA0zPMSvHdkr4UvCOqU";

    // Why: the member is the type. One read as another type — a key stored as a token — would be presented over the
    // wrong transport, and a secret read as another's field would be shown where only the non-secret parts belong.
    [TestMethod]
    public void EachMemberSent_IsItsOwnTypesIdentity_WithItsOwnSecret()
    {
        // Given
        (CredentialInput Input, CredentialIdentity Identity, string? Secret, string? Passphrase)[] sent =
        [
            (new(HttpsToken: new HttpsTokenInput("x-access-token", "https://github.com", "token")),
                new HttpsTokenIdentity("x-access-token", "https://github.com"), "token", null),
            (new(SshKey: new SshKeyInput("github.com", GitHubHostKey, "key", Passphrase: "words")),
                new SshKeyIdentity(null, "github.com", GitHubHostKey), "key", "words"),
            (new(GitHubApp: new GitHubAppInput("123", "app-key")), new GitHubAppIdentity("123"), "app-key", null),
            (new(AwsAccessKey: new AwsAccessKeyInput("AKIAEXAMPLE", "secret-key")),
                new AwsAccessKeyIdentity("AKIAEXAMPLE"), "secret-key", null),
            (new(AwsRole: new AwsRoleInput("arn:aws:iam::123456789012:role/deployer", "acme")),
                new AwsRoleIdentity("arn:aws:iam::123456789012:role/deployer", "acme"), null, null),
            (new(AwsAmbient: new AwsAmbientInput()), new AwsAmbientIdentity(), null, null),
            (new(KubeConfig: new KubeConfigInput("apiVersion: v1")), new KubeConfigIdentity(), "apiVersion: v1", null),
            (new(KubeToken: new KubeTokenInput("https://k8s.example.test:6443", "sa-token")),
                new KubeTokenIdentity("https://k8s.example.test:6443"), "sa-token", null),
            (new(KubeClientCertificate: new KubeClientCertificateInput(
                    "-----BEGIN CERTIFICATE-----", "https://k8s.example.test:6443", "client-key")),
                new KubeClientCertificateIdentity("-----BEGIN CERTIFICATE-----", "https://k8s.example.test:6443"),
                "client-key", null),
            (new(CloudflareApiToken: new CloudflareApiTokenInput("cf-token", "023E105F4ECEF8AD9CA31A8372D0C353")),
                new CloudflareApiTokenIdentity("023e105f4ecef8ad9ca31a8372d0c353"), "cf-token", null),
            (new(CloudflareApiToken: new CloudflareApiTokenInput("cf-token")), new CloudflareApiTokenIdentity(), "cf-token", null),
            (new(AzureServicePrincipal: new AzureServicePrincipalInput(
                    "contoso.onmicrosoft.com", "8F2C6B1E-3D4A-4F5B-9C7D-1E2F3A4B5C6D", "client-secret")),
                new AzureServicePrincipalIdentity("contoso.onmicrosoft.com", "8f2c6b1e-3d4a-4f5b-9c7d-1e2f3a4b5c6d"),
                "client-secret", null),
            (new(AzureAmbient: new AzureAmbientInput("8f2c6b1e-3d4a-4f5b-9c7d-1e2f3a4b5c6d")),
                new AzureAmbientIdentity("8f2c6b1e-3d4a-4f5b-9c7d-1e2f3a4b5c6d"), null, null),
            (new(GcpServiceAccountKey: new GcpServiceAccountKeyInput(GcpKeyFile)),
                new GcpServiceAccountKeyIdentity("deploy@acme-sandbox.iam.gserviceaccount.com"), GcpKeyFile, null),
            (new(GcpImpersonation: new GcpImpersonationInput("Deploy@acme-sandbox.iam.gserviceaccount.com")),
                new GcpImpersonationIdentity("deploy@acme-sandbox.iam.gserviceaccount.com"), null, null),
            (new(GcpAmbient: new GcpAmbientInput()), new GcpAmbientIdentity(), null, null)
        ];

        foreach (var (input, identity, secret, passphrase) in sent)
        {
            // When
            var read = CredentialInputMapping.ToCredential(input);

            // Then
            Assert.AreEqual((identity, secret, passphrase), read, $"{identity.Type}");
        }
    }

    // Why: a member per type the Portal registers, and every one of them read — a member added with no arm would pass
    // the schema and be refused by a mapping that never heard of it.
    [TestMethod]
    public void EveryMember_IsRead() =>
        Assert.HasCount(
            typeof(CredentialInput).GetProperties().Length,
            new[]
            {
                CredentialType.HttpsToken, CredentialType.SshKey, CredentialType.GitHubApp, CredentialType.AwsAccessKey,
                CredentialType.AwsRole, CredentialType.AwsAmbient, CredentialType.KubeConfig, CredentialType.KubeToken,
                CredentialType.KubeClientCertificate, CredentialType.CloudflareApiToken, CredentialType.AzureServicePrincipal,
                CredentialType.AzureAmbient, CredentialType.GcpServiceAccountKey, CredentialType.GcpImpersonation,
                CredentialType.GcpAmbient
            });

    /// <summary>A service account's key file, as Google gives it: the account and the universe are read from it.</summary>
    private const string GcpKeyFile =
        """{"type":"service_account","client_email":"deploy@acme-sandbox.iam.gserviceaccount.com","private_key":"-----BEGIN PRIVATE KEY-----\nMIIB\n-----END PRIVATE KEY-----\n"}""";

    // Why: a key's account is read from its file, so a file that is not a service account's key is refused as the
    // member is read, saying what the file is, rather than stored and refused by Google at the first check.
    [TestMethod]
    public void AKeyFileThatIsNotAServiceAccountsKey_IsRefusedAsItIsRead() =>
        Assert.Contains("'authorized_user'", Assert.ThrowsExactly<OrchestratorDomainException>(() =>
            CredentialInputMapping.ToCredential(new(GcpServiceAccountKey: new GcpServiceAccountKeyInput(
                """{"type":"authorized_user","client_id":"x"}""")))).Message);

    [TestMethod]
    public void ACredentialGivenAsNoTypeOrTwo_IsRefused()
    {
        // When
        Action none = () => CredentialInputMapping.ToCredential(new CredentialInput());
        Action two = () => CredentialInputMapping.ToCredential(
            new CredentialInput(AwsAmbient: new AwsAmbientInput(), KubeConfig: new KubeConfigInput("apiVersion: v1")));

        // Then
        Assert.Contains("none was given", Assert.ThrowsExactly<OrchestratorDomainException>(none).Message);
        Assert.Contains("2 were given", Assert.ThrowsExactly<OrchestratorDomainException>(two).Message);
    }

    // Why: a credential registered with a target is issued where the target is unless it says otherwise; a key left
    // in the commercial partition would be refused by the GovCloud account it was registered for.
    [TestMethod]
    public void AnAwsKeysPartition_LeftUnsaid_IsTheOneItIsGiven()
    {
        // When
        var (unsaid, _, _) = CredentialInputMapping.ToCredential(
            new CredentialInput(AwsAccessKey: new AwsAccessKeyInput("AKIAEXAMPLE", "secret-key")), "aws-us-gov");
        var (said, _, _) = CredentialInputMapping.ToCredential(
            new CredentialInput(AwsAccessKey: new AwsAccessKeyInput("AKIAEXAMPLE", "secret-key", "aws-cn")), "aws-us-gov");

        // Then
        Assert.AreEqual("aws-us-gov", unsaid.CloudName);
        Assert.AreEqual("aws-cn", said.CloudName);
    }

    // Why: the member is the target's type, and each state store is one type's alone: said inside its member, no other
    // type can be sent one.
    [TestMethod]
    public void EachConnectionMember_IsItsOwnTypesConnection()
    {
        // When
        var (account, bucket) = ExecutionTargetInputMapping.ToConnection(new ExecutionTargetConnectionInput(
            AwsAccount: new AwsAccountConnectionInput("000000000001", "aws-us-gov", StateBucket: new StateBucketInput("state", "us-gov-west-1"))));
        var (cluster, none) = ExecutionTargetInputMapping.ToConnection(new ExecutionTargetConnectionInput(
            KubernetesCluster: new KubernetesClusterConnectionInput("https://k8s.example.test:6443")));
        var (cloudflare, _) = ExecutionTargetInputMapping.ToConnection(new ExecutionTargetConnectionInput(
            CloudflareAccount: new CloudflareAccountConnectionInput("023e105f4ecef8ad9ca31a8372d0c353")));
        var (azure, storage) = ExecutionTargetInputMapping.ToConnection(new ExecutionTargetConnectionInput(
            AzureSubscription: new AzureSubscriptionConnectionInput(
                "8F2C6B1E-3D4A-4F5B-9C7D-1E2F3A4B5C6D", "usgovernment",
                StateStorage: new AzureStateStorageInput("WestEurope", "tfstate-rg", "acmetfstate", "tfstate"))));
        var (gcp, gcs) = ExecutionTargetInputMapping.ToConnection(new ExecutionTargetConnectionInput(
            GcpProject: new GcpProjectConnectionInput(
                "Acme-Sandbox", "apis-tpczero.goog", StateBucket: new GcsStateBucketInput("europe-west1", "acme-tfstate"))));

        // Then
        Assert.AreEqual(new AwsAccountConnection("000000000001", AwsPartition.AwsUsGov), account);
        Assert.AreEqual(new StateBucket("state", "us-gov-west-1"), bucket);
        Assert.AreEqual(ExecutionTargetType.KubernetesCluster, cluster.Type);
        Assert.IsNull(none);
        Assert.AreEqual(new CloudflareAccountConnection("023e105f4ecef8ad9ca31a8372d0c353"), cloudflare);
        Assert.AreEqual(
            new AzureSubscriptionConnection("8f2c6b1e-3d4a-4f5b-9c7d-1e2f3a4b5c6d", AzureCloud.UsGovernment), azure);
        Assert.AreEqual(new AzureStateStorage("westeurope", "tfstate-rg", "acmetfstate", "tfstate"), storage);
        Assert.AreEqual(new GcpProjectConnection("acme-sandbox", "apis-tpczero.goog"), gcp);
        Assert.AreEqual(new GcsStateBucket("EUROPE-WEST1", "acme-tfstate"), gcs);
    }

    // Why: a member per type the Portal registers, and every one of them read — a member added with no arm would pass
    // the schema and be refused by a mapping that never heard of it.
    [TestMethod]
    public void EveryConnectionMember_IsRead() =>
        Assert.HasCount(
            typeof(ExecutionTargetConnectionInput).GetProperties().Length,
            new[]
            {
                ExecutionTargetType.AwsAccount, ExecutionTargetType.KubernetesCluster, ExecutionTargetType.CloudflareAccount,
                ExecutionTargetType.AzureSubscription, ExecutionTargetType.GcpProject
            });

    [TestMethod]
    public void AConnectionGivenAsNoTypeOrTwo_IsRefused()
    {
        // When
        Action none = () => ExecutionTargetInputMapping.ToConnection(new ExecutionTargetConnectionInput());
        Action two = () => ExecutionTargetInputMapping.ToConnection(new ExecutionTargetConnectionInput(
            KubernetesCluster: new KubernetesClusterConnectionInput(),
            CloudflareAccount: new CloudflareAccountConnectionInput("023e105f4ecef8ad9ca31a8372d0c353")));

        // Then
        Assert.Contains("none was given", Assert.ThrowsExactly<OrchestratorDomainException>(none).Message);
        Assert.Contains("2 were given", Assert.ThrowsExactly<OrchestratorDomainException>(two).Message);
    }

    // Why: the Portal sends a target with no credential chosen as one with no id. Refused under the credential's own
    // field, the sheet shows it beside the picker rather than as a message about an empty id.
    [TestMethod]
    public void ATargetNamingNoCredential_IsRefusedUnderTheCredentialsField()
    {
        // When
        var result = new RegisterExecutionTargetCommandValidator().Validate(new RegisterExecutionTargetCommand(
            "platform/aws-prod", Guid.CreateVersion7(),
            new ExecutionTargetConnectionInput(AwsAccount: new AwsAccountConnectionInput("000000000001")),
            new TargetCredentialInput(Existing: Guid.Empty)));

        // Then
        Assert.AreEqual("Credential.Existing", result.Errors.Single().PropertyName);
    }
}
