using System.Runtime.CompilerServices;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Infrastructure;

/// <summary>
/// An execution target names the credential it authenticates with and holds none of its own (ADR011), so its rules
/// are mostly about what cannot happen: a credential that does not suit what it authenticates to, one whose owner does
/// not reach it, and a reachability reading outliving the connection or credential it was taken against.
/// </summary>
[TestClass]
public class ExecutionTargetTests
{
    private static readonly Guid OwnerId = Guid.CreateVersion7();

    private static ProtectedSecret Material() =>
        new("ciphertext", "test-purpose", DateTimeOffset.UtcNow);

    private static Credential CredentialOf(CredentialType type, Guid? ownerId = null, string name = "aws-keys")
    {
        var identity = CredentialIdentity.For(
            type,
            username: "x-access-token",
            roleArn: "arn:aws:iam::123456789012:role/deployer",
            clientCertificate: "-----BEGIN CERTIFICATE-----\nMIIB\n-----END CERTIFICATE-----",
            url: "https://github.com",
            serverUrl: "https://k8s.example.test:6443");

        return Credential.Register(
            QualifiedName.In("platform", name),
            identity,
            identity.HoldsSecret ? Material() : null,
            ownerId ?? OwnerId,
            description: null,
            createdById: null);
    }

    private static Credential Named(CredentialType type) => CredentialOf(type);

    private static ExecutionTarget Target(
        ExecutionTargetType type = ExecutionTargetType.AwsAccount,
        Credential? credential = null,
        IEnumerable<string>? capabilities = null,
        IReadOnlyCollection<Guid>? ownerChain = null) =>
        ExecutionTarget.Register(QualifiedName.In("platform", "aws-prod"),
            ExecutionTargetConnection.For(type, "000000000000"),
            credential ?? Named(CredentialType.AwsAccessKey),
            ownerChain ?? [OwnerId],
            OwnerId,
            "seeded",
            capabilities,
            stateStore: null,
            createdById: null);

    // ── An entity per type ──

    // Why: a type of target with no entity is one the API accepts and nothing can build; the store reads a row back as
    // the entity its type names, so two entities for one type would be read as whichever it met first.
    [TestMethod]
    public void EachTypeOfTarget_HasExactlyOneEntity_HoldingItsOwnConnection()
    {
        var entities = typeof(ExecutionTarget).Assembly.GetTypes()
            .Where(type => !type.IsAbstract && typeof(ExecutionTarget).IsAssignableFrom(type))
            .Select(entity => (
                Entity: entity.Name,
                Connection: entity.GetProperty(nameof(ExecutionTarget.Connection),
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance
                    | System.Reflection.BindingFlags.DeclaredOnly)!.PropertyType))
            .ToList();

        Assert.AreSequenceEqual(
            [.. Enum.GetValues<ExecutionTargetType>().Order()],
            [.. entities.Select(each => ((ExecutionTargetConnection)RuntimeHelpers.GetUninitializedObject(each.Connection)).Type).Order()],
            string.Join(", ", entities.Select(each => $"{each.Entity} holds a {each.Connection.Name}")));
    }

    [TestMethod]
    public void ATarget_IsTheEntityOfItsConnectionsType()
    {
        Assert.IsInstanceOfType<AwsAccountTarget>(Target());
        Assert.IsInstanceOfType<KubernetesClusterTarget>(Target(ExecutionTargetType.KubernetesCluster, Named(CredentialType.KubeToken)));
    }

    // Why: a state bucket is S3, so it is an AWS account's alone. Taken by a cluster, it would be stored and never read.
    [TestMethod]
    public void AStateBucket_IsRefused_ForATargetThatIsNotAnAwsAccount()
    {
        var register = () => ExecutionTarget.Register(
            QualifiedName.In("platform", "cluster"), new KubernetesClusterConnection("https://k8s.example.test:6443"),
            Named(CredentialType.KubeToken), [OwnerId], OwnerId, null, null, new StateBucket("bucket", "eu-west-1"), null);

        Assert.Contains("only an AWS account keeps", Assert.ThrowsExactly<OrchestratorDomainException>(register).Message);
    }

    // Why: state storage is an Azure storage account, so it is a subscription's alone. Taken by an AWS account, it
    // would be stored and never read.
    [TestMethod]
    public void StateStorage_IsRefused_ForATargetThatIsNotAnAzureSubscription()
    {
        var register = () => ExecutionTarget.Register(
            QualifiedName.In("platform", "aws"), new AwsAccountConnection("000000000000"), Named(CredentialType.AwsAccessKey),
            [OwnerId], OwnerId, null, null,
            stateStore: new AzureStateStorage("westeurope", "tfstate-rg", "acmetfstate", "tfstate"), createdById: null);

        Assert.Contains("only an Azure subscription keeps", Assert.ThrowsExactly<OrchestratorDomainException>(register).Message);
    }

    // ── The credential suits what it authenticates to ──

    private static Credential CloudflareToken(string? accountId) => Credential.Register(
        QualifiedName.In("platform", "cloudflare"), new CloudflareApiTokenIdentity(accountId), Material(), OwnerId, null, null);

    private static Func<ExecutionTarget> CloudflareTarget(Credential credential) => () => ExecutionTarget.Register(
        QualifiedName.In("platform", "cloudflare-acme"), new CloudflareAccountConnection("023e105f4ecef8ad9ca31a8372d0c353"),
        credential, [OwnerId], OwnerId, null, null, stateStore: null, createdById: null);

    // Why: an account's token opens that account alone, so a target naming another account's would fail every run;
    // a user's token opens whatever its user may, which only Cloudflare can say.
    [TestMethod]
    public void ACloudflareAccount_NamesItsOwnAccountsToken_OrAUsers()
    {
        // Given
        var own = CloudflareToken("023e105f4ecef8ad9ca31a8372d0c353");
        var users = CloudflareToken(null);
        var another = CloudflareToken("a17392fd80a42fd8283b806a00b5cdd6");

        // When
        var registered = CloudflareTarget(own)();
        var named = CloudflareTarget(users)();
        var refused = CloudflareTarget(another);

        // Then
        Assert.IsInstanceOfType<CloudflareAccountTarget>(registered);
        Assert.AreEqual(CredentialMethod.CloudflareApiToken, named.Method);
        Assert.Contains("opens only that account", Assert.ThrowsExactly<OrchestratorDomainException>(refused).Message);
    }

    // Why: the subscription is what every resource lands in and what the provider is given; a target that names none,
    // or not as Azure writes one, is refused where it is typed.
    [TestMethod]
    public void AnAzureSubscription_IsNamedByItsId_AndReachedByAServicePrincipalOrAManagedIdentity()
    {
        // Given
        var subscription = new AzureSubscriptionConnection("8F2C6B1E-3D4A-4F5B-9C7D-1E2F3A4B5C6D");
        Credential Azure(CredentialIdentity identity) => Credential.Register(
            QualifiedName.In("platform", "azure"), identity, identity.HoldsSecret ? Material() : null, OwnerId, null, null);

        // When
        var principal = ExecutionTarget.Register(
            QualifiedName.In("platform", "azure-prod"), subscription,
            Azure(new AzureServicePrincipalIdentity("contoso", "8f2c6b1e-3d4a-4f5b-9c7d-1e2f3a4b5c6d")),
            [OwnerId], OwnerId, null, null, stateStore: null, createdById: null);
        var ambient = ExecutionTarget.Register(
            QualifiedName.In("platform", "azure-ops"), subscription, Azure(new AzureAmbientIdentity()),
            [OwnerId], OwnerId, null, null, stateStore: null, createdById: null);
        var none = () => new AzureSubscriptionConnection("prod");

        // Then
        Assert.AreEqual("8f2c6b1e-3d4a-4f5b-9c7d-1e2f3a4b5c6d", subscription.SubscriptionId);
        Assert.AreEqual(CredentialMethod.AzureServicePrincipal, Assert.IsInstanceOfType<AzureSubscriptionTarget>(principal).Method);
        Assert.AreEqual(CredentialMethod.AzureAmbient, ambient.Method);
        Assert.Contains("Overview page", Assert.ThrowsExactly<OrchestratorDomainException>(none).Message);
    }

    [TestMethod]
    public void ChangingACloudflareAccountsTokenToAnotherAccounts_IsRefused()
    {
        // Given
        var target = CloudflareTarget(CloudflareToken(null))();

        // When
        var change = () => target.ChangeCredential(CloudflareToken("a17392fd80a42fd8283b806a00b5cdd6"), [OwnerId], null);

        // Then
        Assert.Contains("opens only that account", Assert.ThrowsExactly<OrchestratorDomainException>(change).Message);
    }

    [TestMethod]
    public void ACredentialOfATypeTheTargetTypeDoesNotTake_IsRefused()
    {
        // Given / When
        var register = () => Target(ExecutionTargetType.AwsAccount, Named(CredentialType.KubeToken));

        // Then
        var error = Assert.ThrowsExactly<OrchestratorDomainException>(register);
        Assert.Contains("not a way to authenticate", error.Message);
    }

    [TestMethod]
    public void ACredentialNoTargetAuthenticatesWith_CannotBeNamed()
    {
        // Given / When
        var name = () => ExecutionTarget.EnsureMayName(CredentialOf(CredentialType.HttpsToken), [OwnerId]);

        // Then
        var error = Assert.ThrowsExactly<OrchestratorDomainException>(name);
        Assert.Contains("no target authenticates with", error.Message);
    }

    // Why: the refusal names what to use instead. When the Azure, Google and Cloudflare types came, a fixed list in
    // the message still named only AWS and Kubernetes, sending a reader away from the types that would work.
    [TestMethod]
    public void TheRefusal_NamesEveryTypeATargetTakes()
    {
        // Given / When
        var error = Assert.ThrowsExactly<OrchestratorDomainException>(
            () => ExecutionTarget.EnsureMayName(CredentialOf(CredentialType.HttpsToken), [OwnerId]));

        // Then
        foreach (var type in Enum.GetValues<CredentialType>().Where(type => CredentialIdentity.TargetMethodFor(type) is not null))
            Assert.Contains(type.ToString(), error.Message);
    }

    // Why: a credential's owner decides where its secret goes; a team pointing its target at a credential no group
    // above it holds would spend somebody else's account.
    [TestMethod]
    public void ACredentialWhoseOwnerDoesNotReachTheTarget_CannotBeNamed()
    {
        // Given — owned by a sibling group, not by the target's or one above it
        var credential = CredentialOf(CredentialType.AwsRole, ownerId: Guid.CreateVersion7());

        // When
        var name = () => ExecutionTarget.EnsureMayName(credential, [OwnerId, Guid.CreateVersion7()]);

        // Then
        var error = Assert.ThrowsExactly<OrchestratorDomainException>(name);
        Assert.Contains("does not reach this target's owner", error.Message);
    }

    [TestMethod]
    public void ACredentialAnAncestorOwns_CanBeNamed()
    {
        // Given
        var root = Guid.CreateVersion7();
        var credential = CredentialOf(CredentialType.AwsRole, ownerId: root);

        // When
        var target = Target(credential: credential, ownerChain: [OwnerId, root]);

        // Then
        Assert.AreEqual(credential.Id, target.Registered!.CredentialId);
        Assert.AreEqual(CredentialMethod.AwsAssumeRole, target.Method);
    }

    // Why: a registered target names the credential it authenticates with, and has no parent to exchange through.
    // A credential type reached by exchange would register a target issued no session, with nothing to say why.
    [TestMethod]
    public void NoCredentialType_IsReachedByExchange()
    {
        Assert.IsFalse(Enum.GetValues<CredentialType>().Any(type =>
            CredentialIdentity.TargetMethodFor(type) is { } method && CredentialMethodRules.Of(method).IsExchange));
    }

    [TestMethod]
    public void AGeneratedTargetReachedByAMethodThatIsNoExchange_IsRefused()
    {
        // Given / When
        var generate = () => Generated(Target(), CredentialMethod.AwsStaticKeys, Cluster());

        // Then
        var error = Assert.ThrowsExactly<OrchestratorDomainException>(generate);
        Assert.Contains("must be reached by exchange", error.Message);
    }

    // Why: a generated target is reached through the registered target its level was built in. Through another
    // generated one, the exchange would have no credential of its own to start from.
    [TestMethod]
    public void AGeneratedTargetsParent_IsARegisteredOne()
    {
        // Given
        var cluster = Generated(Target(), CredentialMethod.EksIamTokenExchange, Cluster());

        // When
        var generate = () => Generated(cluster, CredentialMethod.EksIamTokenExchange, Cluster());

        // Then
        var error = Assert.ThrowsExactly<OrchestratorDomainException>(generate);
        Assert.Contains("reached through an AwsAccount", error.Message);
    }

    // Why: what a generated target is reached through, what built it and where are what a rebuilt level finds it by,
    // and the session exchanges its parent's credential.
    [TestMethod]
    public void AGeneratedTarget_SaysItsParentWhatBuiltItAndWhere_AndHoldsNoCredential()
    {
        // Given
        var parent = Target();
        var environment = Guid.CreateVersion7();

        // When
        var cluster = ExecutionTarget.Generate(
            QualifiedName.In("platform", "orders-cluster"), CredentialMethod.EksIamTokenExchange, Cluster(), parent,
            EntityRef.To("environment", environment), environment, "eu-west", OwnerId, description: null, createdById: null);

        // Then
        Assert.AreEqual(parent.Id, cluster.Generated!.Parent.Id);
        Assert.AreEqual(environment, cluster.Generated.EnvironmentId);
        Assert.AreEqual("eu-west", cluster.Generated.SlotName);
        Assert.IsNull(cluster.Registered);
        Assert.IsInstanceOfType<KubernetesClusterTarget>(cluster);
        Assert.AreEqual(CredentialMethod.EksIamTokenExchange, cluster.Method);
        Assert.IsTrue(cluster.IsGenerated);
        Assert.HasCount(1, cluster.DomainEvents!.OfType<ExecutionTargetGeneratedDomainEvent>());
    }

    // Why: a generated target follows what its blueprint builds. Edited by hand, the next build would overwrite the
    // edit without a word; refused, it says where to change it.
    [TestMethod]
    public void AGeneratedTarget_IsNotEditedByHand()
    {
        // Given
        var cluster = Generated(Target(), CredentialMethod.EksIamTokenExchange, Cluster());

        // When
        Action[] edits =
        [
            () => cluster.Rename(QualifiedName.In("platform", "renamed"), null),
            () => cluster.UpdateConnection(Cluster(), TargetUse.None, null),
            () => cluster.ChangeCredential(Named(CredentialType.KubeToken), [OwnerId], null),
            () => cluster.Decommission(null)
        ];

        // Then
        foreach (var edit in edits)
            Assert.Contains("follows what that blueprint builds", Assert.ThrowsExactly<OrchestratorDomainException>(edit).Message);
    }

    private static KubernetesClusterConnection Cluster() =>
        new("https://cluster.example", "Q0E=", "orders", eks: new EksCluster("orders", "eu-west-1"));

    private static ExecutionTarget Generated(
        ExecutionTarget parent, CredentialMethod method, ExecutionTargetConnection connection) =>
        ExecutionTarget.Generate(QualifiedName.In("platform", "orders-cluster"), method, connection, parent,
            EntityRef.To("environment", Guid.NewGuid()), Guid.NewGuid(), slotName: null, OwnerId, description: null,
            createdById: null);

    // Why: the material is ciphertext by the time it reaches the domain, and an interpolation that leaked
    // it would do so into whatever log or exception message happened to be built.
    [TestMethod]
    public void AProtectedSecret_RevealsNothingWhenPrinted()
    {
        // Given / When
        var rendered = $"{Material()}";

        // Then
        Assert.AreEqual("[protected]", rendered);
        Assert.DoesNotContain("ciphertext", rendered);
    }

    // ── Verification is an observation ──

    [TestMethod]
    public void RecordingTheSameVerificationTwice_RaisesOneEvent()
    {
        // Given
        var target = Target();
        target.ClearDomainEvents();

        // When
        target.RecordVerification(VerificationStatus.Reachable, null, DateTimeOffset.UtcNow);
        target.RecordVerification(VerificationStatus.Reachable, null, DateTimeOffset.UtcNow.AddMinutes(5));

        // Then — the probe runs constantly and mostly finds the same answer, so only a transition is news.
        Assert.HasCount(
            1,
            target.DomainEvents!.OfType<ExecutionTargetVerificationChangedDomainEvent>().ToArray());
        Assert.IsTrue(target.IsVerified);
    }

    // Why: a stale Reachable is worse than Unknown, because it is the reading somebody would rely on.
    [TestMethod]
    public void ChangingTheConnection_InvalidatesWhatWasObservedAgainstTheOldOne()
    {
        // Given
        var target = Target();
        target.RecordVerification(VerificationStatus.Reachable, null, DateTimeOffset.UtcNow);

        // When
        target.UpdateConnection(
            new AwsAccountConnection("000000000001", emulatorUrl: "https://floci-aws-lembos.dev.localhost:4566/", usePathStyle: true),
            TargetUse.None,
            modifiedByUserId: null);

        // Then
        Assert.AreEqual(VerificationStatus.Unknown, target.VerificationStatus);
        Assert.IsNull(target.VerifiedAt);
        Assert.IsFalse(target.IsVerified);
    }

    [TestMethod]
    public void ChangingTheCredential_InvalidatesTheReadingAndSaysSo()
    {
        // Given
        var target = Target();
        target.RecordVerification(VerificationStatus.Reachable, null, DateTimeOffset.UtcNow);
        target.ClearDomainEvents();
        var role = CredentialOf(CredentialType.AwsRole, name: "deployer");

        // When
        target.ChangeCredential(role, [OwnerId], modifiedByUserId: null);

        // Then
        Assert.AreEqual(VerificationStatus.Unknown, target.VerificationStatus);
        Assert.AreEqual(role.Id, target.Registered!.CredentialId);
        var changed = target.DomainEvents!.OfType<ExecutionTargetCredentialChangedDomainEvent>().Single();
        Assert.AreEqual("platform/deployer", changed.CredentialName);
        Assert.IsNotNull(target.CheckRequestedAt);
    }

    [TestMethod]
    public void NamingTheSameCredentialAgain_ChangesNothing()
    {
        // Given
        var credential = CredentialOf(CredentialType.AwsAccessKey);
        var target = Target(credential: credential);
        target.ClearDomainEvents();

        // When
        target.ChangeCredential(credential, [OwnerId], null);

        // Then
        Assert.IsEmpty(target.DomainEvents ?? []);
    }

    [TestMethod]
    public void ChangingToACredentialTheTypeDoesNotTake_IsRefused()
    {
        // Given
        var target = Target();

        // When
        var change = () => target.ChangeCredential(Named(CredentialType.KubeConfig), [OwnerId], modifiedByUserId: null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(change);
    }

    // ── Capabilities and the derived provider ──

    [TestMethod]
    public void TheProviderIsDerivedFromTheTypeRatherThanStored()
    {
        // Given / When / Then — a stored second opinion is one an operator could get wrong.
        Assert.AreEqual("aws", Target().Provider);
        Assert.AreEqual(
            "kubernetes",
            Target(ExecutionTargetType.KubernetesCluster, Named(CredentialType.KubeConfig)).Provider);
    }

    [TestMethod]
    public void HasCapabilities_IsTrueOnlyWhenEveryOneIsAdvertised()
    {
        // Given
        var target = Target(capabilities: ["hardened-runtime", "pci-dss"]);

        // When / Then
        Assert.IsTrue(target.HasCapabilities(["pci-dss"]));
        Assert.IsTrue(target.HasCapabilities([]));
        Assert.IsFalse(target.HasCapabilities(["pci-dss", "gpu"]));
    }

    // An emulator is marked by where it listens, so there is no way to be one without saying where.
    [TestMethod]
    public void AnEmulator_IsWhatMarksATargetEmulated()
    {
        // Given / When
        var real = new AwsAccountConnection("000000000000");
        var emulated = new AwsAccountConnection(null, emulatorUrl: "https://floci-aws-lembos.dev.localhost:4566/", usePathStyle: true);

        // Then
        Assert.IsFalse(real.IsEmulated);
        Assert.IsTrue(emulated.IsEmulated);
    }

    [TestMethod]
    public void AnEndpointThatIsNotAnAbsoluteHttpUrl_IsRefused()
    {
        // Given / When
        var build = () => new AwsAccountConnection(null, emulatorUrl: "floci-aws:4566");

        // Then
        var error = Assert.ThrowsExactly<OrchestratorDomainException>(build);
        Assert.Contains("absolute http or https URL", error.Message);
    }

    // ── A connection per type ──

    [TestMethod]
    public void ATarget_IsOfItsConnectionsType()
    {
        // Given / When
        var target = Target(ExecutionTargetType.KubernetesCluster, Named(CredentialType.KubeToken));

        // Then
        Assert.AreEqual(ExecutionTargetType.KubernetesCluster, target.Type);
        Assert.IsInstanceOfType<KubernetesClusterConnection>(target.Connection);
        Assert.AreEqual("kubernetes", target.Provider);
    }

    // Why: an account edited into a cluster would keep the account's trail, checks and the slots that name it, while
    // every run then reached something else.
    [TestMethod]
    public void AConnectionOfAnotherType_IsRefused()
    {
        // Given
        var target = Target();

        // When
        var change = () => target.UpdateConnection(new KubernetesClusterConnection("https://cluster.example"), TargetUse.None, null);

        // Then
        var error = Assert.ThrowsExactly<OrchestratorDomainException>(change);
        Assert.Contains("is an AwsAccount", error.Message);
        Assert.IsInstanceOfType<AwsAccountConnection>(target.Connection);
    }

    // Why: a field another type reads was stored, shown and carried along by edits when every type shared one shape.
    [TestMethod]
    public void FieldsGivenFlat_AreReadOnlyByTheTypeThatHasThem()
    {
        // Given / When
        var account = ExecutionTargetConnection.For(
            ExecutionTargetType.AwsAccount, "000000000001", serverUrl: "https://cluster.example", clusterName: "prod",
            region: "eu-north-1");
        var cluster = ExecutionTargetConnection.For(
            ExecutionTargetType.KubernetesCluster, "000000000001", serverUrl: "https://cluster.example",
            clusterName: "prod", region: "eu-north-1", @namespace: "orders");

        // Then
        Assert.AreEqual(new AwsAccountConnection("000000000001"), account);
        Assert.IsEmpty(account.Fields);
        Assert.AreEqual(new EksCluster("prod", "eu-north-1"), ((KubernetesClusterConnection)cluster).Eks);
        Assert.HasCount(4, cluster.Fields);
    }

    // ── Which of a vendor's clouds (ADR011) ──

    // Why: a commercial key is not accepted in GovCloud. A target naming one would fail every session with an answer
    // that reads like a wrong secret.
    [TestMethod]
    public void ACredentialIssuedInAnotherPartition_IsRefused()
    {
        // Given
        var commercialKey = Named(CredentialType.AwsAccessKey);

        // When
        var register = () => ExecutionTarget.Register(
            QualifiedName.In("platform", "aws-gov"),
            new AwsAccountConnection("000000000001", AwsPartition.AwsUsGov),
            commercialKey,
            [OwnerId],
            OwnerId,
            null,
            null,
            stateStore: null,
            createdById: null);

        // Then
        Assert.Contains("issued in aws", Assert.ThrowsExactly<OrchestratorDomainException>(register).Message);
    }

    // Why: a sovereign cloud's key is not accepted in Google's universe, nor the other way round. Named across them, a
    // project would fail every session at Google rather than where it is registered.
    [TestMethod]
    public void AGoogleCredentialFromAnotherUniverse_IsRefused()
    {
        // Given
        var sovereignKey = Credential.Register(
            QualifiedName.In("platform", "gcp-key"),
            new GcpServiceAccountKeyIdentity("deploy@acme-sandbox.iam.gserviceaccount.com", "apis-tpczero.goog"),
            new ProtectedSecret("ciphertext", "test", DateTimeOffset.UtcNow), OwnerId, null, null);

        // When
        var register = () => ExecutionTarget.Register(
            QualifiedName.In("platform", "gcp-sandbox"), new GcpProjectConnection("acme-sandbox"), sovereignKey, [OwnerId],
            OwnerId, null, null, stateStore: null, createdById: null);

        // Then
        Assert.Contains("issued in apis-tpczero.goog", Assert.ThrowsExactly<OrchestratorDomainException>(register).Message);
    }

    [TestMethod]
    public void MovingAnAccountIntoAnotherPartition_IsRefusedWhileItsCredentialIsNotThere()
    {
        // Given
        var target = Target();

        // When
        var move = () => target.UpdateConnection(new AwsAccountConnection("000000000000", AwsPartition.AwsCn), TargetUse.None, null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(move);
        Assert.AreEqual("aws", target.Connection.CloudName);
    }

    // Why: GovCloud and China are reached at AWS's own endpoints with every check on. Treated as emulators, every
    // service would be pointed at one host with its checks off.
    [TestMethod]
    public void AnotherPartition_IsNotAnEmulator()
    {
        // Given / When
        var gov = ExecutionTargetConnection.For(ExecutionTargetType.AwsAccount, "000000000001", cloud: "aws-us-gov");

        // Then
        Assert.IsFalse(gov.IsEmulated);
        Assert.AreEqual(AwsPartition.AwsUsGov, ((AwsAccountConnection)gov).Partition);
    }

    // Why: the account is what every resource a module builds through the target lands in, and what its provider block
    // is given, so a target that names none, or one Cloudflare would not recognise, is refused where it is typed.
    [TestMethod]
    public void ACloudflareAccount_IsNamedByItsId_AsCloudflareWritesIt()
    {
        // Given / When
        var connection = ExecutionTargetConnection.For(
            ExecutionTargetType.CloudflareAccount, " 023E105F4ECEF8AD9CA31A8372D0C353 ");
        var none = () => ExecutionTargetConnection.For(ExecutionTargetType.CloudflareAccount);

        // Then
        Assert.AreEqual("023e105f4ecef8ad9ca31a8372d0c353", Assert.IsInstanceOfType<CloudflareAccountConnection>(connection).AccountId);
        Assert.AreEqual("cloudflare", connection.Provider);
        Assert.IsFalse(ExecutionTargetTypeRules.Of(ExecutionTargetType.CloudflareAccount).TakesRegion);
        Assert.Contains("needs the account's id", Assert.ThrowsExactly<OrchestratorDomainException>(none).Message);
    }

    // Why: a project is found by its id. Its name may be changed by anybody who owns it and its number says nothing to a
    // reader, so either would point a provider at a project nobody meant, or at none.
    [TestMethod]
    [DataRow("Acme Prod")]
    [DataRow("123456789012")]
    [DataRow("acme")]
    [DataRow("acme-prod-")]
    [DataRow("a-project-id-longer-than-thirty")]
    public void AProjectIdThatIsNotGooglesId_IsRefused_SayingWhatOneIs(string projectId)
    {
        var connect = () => new GcpProjectConnection(projectId);

        Assert.Contains("6 to 30 lowercase letters", Assert.ThrowsExactly<OrchestratorDomainException>(connect).Message);
    }

    [TestMethod]
    public void AProject_IsItsIdLowerCased_InGooglesUniverse_AndRequired()
    {
        // When
        var project = new GcpProjectConnection(" Acme-Sandbox ");
        var none = () => ExecutionTargetConnection.For(ExecutionTargetType.GcpProject);

        // Then
        Assert.AreEqual("acme-sandbox", project.ProjectId);
        Assert.AreEqual("googleapis.com", project.CloudName);
        Assert.IsTrue(ExecutionTargetTypeRules.Of(ExecutionTargetType.GcpProject).TakesRegion);
        Assert.Contains("needs the project's id", Assert.ThrowsExactly<OrchestratorDomainException>(none).Message);
    }

    [TestMethod]
    public void AUniverseDomainThatIsNotADomain_IsRefused()
    {
        // Given / When
        var connect = () => new GcpProjectConnection("acme-prod", "https://googleapis.com");

        // Then
        Assert.Contains("not a universe domain", Assert.ThrowsExactly<OrchestratorDomainException>(connect).Message);
    }

    [TestMethod]
    public void AGeneratedClusterMissingAFieldItsExchangeNeeds_IsRefused()
    {
        // Given
        var parent = Target();
        var connection = new KubernetesClusterConnection(
            "https://cluster.example", "Q0E=", "orders", eks: null);

        // When
        var generate = () => ExecutionTarget.Generate(
            QualifiedName.In("platform", "orders-cluster"),
            CredentialMethod.EksIamTokenExchange,
            connection,
            parent,
            EntityRef.To("environment", Guid.NewGuid()),
            Guid.NewGuid(),
            slotName: null,
            OwnerId,
            description: null,
            createdById: null);

        // Then
        var error = Assert.ThrowsExactly<OrchestratorDomainException>(generate);
        Assert.Contains("clusterName, region", error.Message);
    }

    // ── State bucket ──

    [TestMethod]
    public void AStateBucket_NamesItselfAndWhereItIs()
    {
        Assert.Contains("needs a name", Assert.ThrowsExactly<OrchestratorDomainException>(() => new StateBucket(" ", "eu-west-1")).Message);
        Assert.Contains("region", Assert.ThrowsExactly<OrchestratorDomainException>(() => new StateBucket("bucket", " ")).Message);
        Assert.AreEqual("s3://bucket", new StateBucket(" bucket ", "eu-west-1").ToString());
    }

    [TestMethod]
    public void TheSameStateBucket_SetAgain_ChangesNothing()
    {
        // Given
        var target = (AwsAccountTarget)Target();
        target.SetStateBucket(new StateBucket("bucket", "eu-west-1"), null);
        var token = target.ConcurrencyToken;
        target.ClearDomainEvents();

        // When
        target.SetStateBucket(new StateBucket("bucket", "eu-west-1"), null);

        // Then
        Assert.AreEqual(token, target.ConcurrencyToken);
        Assert.IsNull(target.DomainEvents?.FirstOrDefault());
    }

    // ── State storage ──

    // Why: Azure refuses a storage account or container named outside its rules only when the storage is made, at a
    // level's first run; refused where it is typed, the name is fixed before anything waits on it. The location is the
    // one part that must be said, since a subscription has none to fall back on.
    [TestMethod]
    public void StateStorage_IsNamedAsAzureNamesIt_AndSaysItsLocation()
    {
        // When
        var storage = new AzureStateStorage(" WestEurope ", " tfstate-rg ", "acmetfstate", "tf-state");
        var located = new AzureStateStorage("westeurope", resourceGroup: " ");
        var refused = new Func<AzureStateStorage>[]
        {
            () => new AzureStateStorage(" "),
            () => new AzureStateStorage("westeurope", storageAccount: "Acme-State"),
            () => new AzureStateStorage("westeurope", container: "tf--state")
        };

        // Then
        Assert.AreEqual(("westeurope", "tfstate-rg"), (storage.Location, storage.ResourceGroup));
        Assert.AreEqual("acmetfstate/tf-state", storage.ToString());
        Assert.AreEqual((null, null, null), (located.ResourceGroup, located.StorageAccount, located.Container));
        Assert.AreEqual("storage made in westeurope", located.ToString());
        foreach (var name in refused)
            Assert.ThrowsExactly<OrchestratorDomainException>(name);
    }

    // Why: the subscription's check reads its state container, so a reading taken of other storage would be relied on
    // for storage it never read; the same storage set again is no change, and asks nothing.
    [TestMethod]
    public void StateStorage_Changed_AsksForACheck_AndSetAgain_ChangesNothing()
    {
        // Given
        var target = (AzureSubscriptionTarget)ExecutionTarget.Register(
            QualifiedName.In("platform", "azure-prod"), new AzureSubscriptionConnection("8f2c6b1e-3d4a-4f5b-9c7d-1e2f3a4b5c6d"),
            Credential.Register(QualifiedName.In("platform", "azure"), new AzureAmbientIdentity(), null, OwnerId, null, null),
            [OwnerId], OwnerId, null, null, stateStore: null, createdById: null);
        target.SetStateStorage(new AzureStateStorage("westeurope", "tfstate-rg", "acmetfstate", "tfstate"), null);
        var token = target.ConcurrencyToken;
        target.ClearDomainEvents();

        // When
        target.SetStateStorage(new AzureStateStorage("westeurope", "tfstate-rg", "acmetfstate", "tfstate"), null);
        var unchanged = target.ConcurrencyToken;
        target.SetStateStorage(null, null);

        // Then
        Assert.AreEqual(token, unchanged);
        Assert.IsNull(target.StateStorage);
        Assert.HasCount(1, target.DomainEvents!.OfType<ExecutionTargetStateStorageChangedDomainEvent>());
        Assert.HasCount(1, target.DomainEvents!.OfType<ExecutionTargetCheckRequestedDomainEvent>());
        Assert.IsTrue(target.IsCheckPending);
    }

    // ── Cloud Storage state bucket ──

    // Why: Cloud Storage refuses a bucket named outside its rules only when it is made, at a level's first run; refused
    // where it is typed, the name is fixed before anything waits on it. The location is the one part that must be said,
    // since a project has none to fall back on, and it is kept as Cloud Storage writes it.
    [TestMethod]
    public void AGcsStateBucket_IsNamedAsCloudStorageNamesIt_AndSaysItsLocation()
    {
        // When
        var named = new GcsStateBucket(" europe-west1 ", " acme_tf-state ");
        var located = new GcsStateBucket("eu", " ");
        var refused = new Func<GcsStateBucket>[]
        {
            () => new GcsStateBucket(" "),
            () => new GcsStateBucket("eu west"),
            () => new GcsStateBucket("EU", "Acme-State"),
            () => new GcsStateBucket("EU", "acme.state"),
            () => new GcsStateBucket("EU", "google-state"),
            () => new GcsStateBucket("EU", "goog-state"),
            () => new GcsStateBucket("EU", "ab")
        };

        // Then
        Assert.AreEqual(("EUROPE-WEST1", "acme_tf-state"), (named.Location, named.BucketName));
        Assert.AreEqual("gs://acme_tf-state", named.ToString());
        Assert.IsNull(located.BucketName);
        Assert.AreEqual("a bucket made in EU", located.ToString());
        foreach (var bucket in refused)
            Assert.ThrowsExactly<OrchestratorDomainException>(bucket);
    }

    // Why: the project's check reads its state bucket, so a reading taken of another bucket would be relied on for one it
    // never read; the same bucket set again is no change, and asks nothing.
    [TestMethod]
    public void AGcsStateBucket_Changed_AsksForACheck_AndSetAgain_ChangesNothing()
    {
        // Given
        var target = (GcpProjectTarget)ExecutionTarget.Register(
            QualifiedName.In("platform", "gcp-prod"), new GcpProjectConnection("acme-prod"),
            Credential.Register(QualifiedName.In("platform", "gcp"), new GcpAmbientIdentity(), null, OwnerId, null, null),
            [OwnerId], OwnerId, null, null, stateStore: null, createdById: null);
        target.SetStateStore(new GcsStateBucket("EU", "acme-tfstate"), null);
        var token = target.ConcurrencyToken;
        target.ClearDomainEvents();

        // When
        target.SetStateBucket(new GcsStateBucket("eu", "acme-tfstate"), null);
        var unchanged = target.ConcurrencyToken;
        target.SetStateBucket(null, null);

        // Then
        Assert.AreEqual(token, unchanged);
        Assert.IsNull(target.StateBucket);
        Assert.HasCount(1, target.DomainEvents!.OfType<ExecutionTargetStateBucketChangedDomainEvent>());
        Assert.HasCount(1, target.DomainEvents!.OfType<ExecutionTargetCheckRequestedDomainEvent>());
        Assert.IsTrue(target.IsCheckPending);
    }

    // Why: each state store is one type of target's alone; one handed to another type would be kept where nothing reads
    // it, and the levels it was meant for would keep their state somewhere else without a word.
    [TestMethod]
    public void AStateStore_OfAnotherTypeOfTarget_IsRefused_WhenRegisteredOrSet()
    {
        // Given
        var project = (GcpProjectTarget)ExecutionTarget.Register(
            QualifiedName.In("platform", "gcp-test"), new GcpProjectConnection("acme-test"),
            Credential.Register(QualifiedName.In("platform", "gcp"), new GcpAmbientIdentity(), null, OwnerId, null, null),
            [OwnerId], OwnerId, null, null, stateStore: null, createdById: null);

        // When
        var registered = () => ExecutionTarget.Register(
            QualifiedName.In("platform", "aws"), new AwsAccountConnection("000000000000"), Named(CredentialType.AwsAccessKey),
            [OwnerId], OwnerId, null, null, stateStore: new GcsStateBucket("EU"), createdById: null);
        var set = () => project.SetStateStore(new StateBucket("bucket", "eu-west-1"), null);
        var kept = () => Target().SetStateStore(new GcsStateBucket("EU"), null);

        // Then
        Assert.Contains("only a GCP project keeps", Assert.ThrowsExactly<OrchestratorDomainException>(registered).Message);
        Assert.Contains("only an AWS account keeps", Assert.ThrowsExactly<OrchestratorDomainException>(set).Message);
        Assert.Contains("only a GCP project keeps", Assert.ThrowsExactly<OrchestratorDomainException>(kept).Message);
    }

    // ── Connection checks ──

    [TestMethod]
    public void Registering_AsksForACheck()
    {
        var target = Target();

        Assert.IsTrue(target.IsCheckPending);
        Assert.HasCount(1, target.DomainEvents!.OfType<ExecutionTargetCheckRequestedDomainEvent>());
    }

    // ── Where it is, while something stands there ──

    private static readonly TargetUse InUse = new(2, ["northwind/sandbox-default-kubernetes"]);

    // Why: what was built through a target is in its place. Pointed at another account, the target would lead somewhere
    // its instances are not, and their next update would build them again from nothing there.
    [TestMethod]
    public void PointingATargetAtAnotherPlace_WhileAnythingStandsOnIt_IsRefused()
    {
        // Given
        var target = Target();

        // When
        var move = () => target.UpdateConnection(new AwsAccountConnection("111111111111"), InUse, null);

        // Then
        var refusal = Assert.ThrowsExactly<OrchestratorDomainException>(move);
        Assert.Contains("2 instances stand on it", refusal.Message);
        Assert.Contains("northwind/sandbox-default-kubernetes is reached through it", refusal.Message);
        Assert.AreEqual(new AwsAccountConnection("000000000000"), target.Connection);
    }

    // Why: an emulator or a CA says how the same place is reached. Refused like a move, a target could not follow its
    // emulator to a new address while anything stood on it.
    [TestMethod]
    public void ChangingHowTheSamePlaceIsReached_WhileAnythingStandsOnIt_IsTaken()
    {
        // Given
        var target = Target();

        // When
        target.UpdateConnection(
            new AwsAccountConnection("000000000000", emulatorUrl: "https://floci.example.test:4566", usePathStyle: true),
            InUse, null);

        // Then
        Assert.AreEqual("https://floci.example.test:4566", target.Connection.EmulatorUrl);
        Assert.IsTrue(target.IsCheckPending);
    }

    // Why: nothing stands on a target nothing was built through, so where it is may still be corrected.
    [TestMethod]
    public void PointingATargetAtAnotherPlace_WithNothingOnIt_IsTaken()
    {
        // Given
        var target = Target();

        // When
        target.UpdateConnection(new AwsAccountConnection("111111111111"), TargetUse.None, null);

        // Then
        Assert.AreEqual("111111111111", ((AwsAccountConnection)target.Connection).AccountId);
    }

    // Why: the place is what was built in, not how it is reached. A CA renewed, or an emulator moved, names the same
    // place; another server, namespace, account or partition does not.
    [TestMethod]
    public void AConnection_NamesTheSamePlace_ByWhatWasBuiltIn()
    {
        var cluster = new KubernetesClusterConnection("https://k8s.example.test:6443", "Q0E=", "orders");

        Assert.IsTrue(cluster.NamesSamePlaceAs(new KubernetesClusterConnection("https://k8s.example.test:6443", "TkVX", "orders")));
        Assert.IsFalse(cluster.NamesSamePlaceAs(new KubernetesClusterConnection("https://k8s.example.test:6443", "Q0E=", "billing")));
        Assert.IsFalse(cluster.NamesSamePlaceAs(new KubernetesClusterConnection("https://other.example.test:6443", "Q0E=", "orders")));
        Assert.IsTrue(new AwsAccountConnection("000000000000").NamesSamePlaceAs(
            new AwsAccountConnection("000000000000", emulatorUrl: "https://floci.example.test:4566")));
        Assert.IsFalse(new AwsAccountConnection("000000000000").NamesSamePlaceAs(
            new AwsAccountConnection("000000000000", AwsPartition.AwsUsGov)));
    }

    // Why: a target re-pointed or re-keyed is reached differently, and only a check says whether it still is.
    [TestMethod]
    public void UpdateConnection_AsksForACheck()
    {
        // Given
        var target = Target();
        target.RecordVerification(VerificationStatus.Reachable, null, DateTimeOffset.UtcNow);
        target.ClearDomainEvents();

        // When
        target.UpdateConnection(new AwsAccountConnection("111111111111"), TargetUse.None, null);

        // Then
        Assert.IsTrue(target.IsCheckPending);
        Assert.AreEqual(VerificationStatus.Unknown, target.VerificationStatus);
        Assert.HasCount(1, target.DomainEvents!.OfType<ExecutionTargetCheckRequestedDomainEvent>());
    }

    [TestMethod]
    public void RecordVerification_AnswersTheOutstandingCheck()
    {
        // Given
        var target = Target();

        // When
        target.RecordVerification(VerificationStatus.Unauthorized, "refused", DateTimeOffset.UtcNow);

        // Then
        Assert.IsFalse(target.IsCheckPending);
        Assert.AreEqual(VerificationStatus.Unauthorized, target.VerificationStatus);
    }

    [TestMethod]
    public void RequestCheck_OnADecommissionedTarget_IsRefused()
    {
        // Given
        var target = Target();
        target.Decommission(null);

        // When
        var request = () => target.RequestCheck(null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(request);
    }
}
