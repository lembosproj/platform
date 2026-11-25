using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Infrastructure;

/// <summary>
/// A blueprint says what it builds that work is deployed into, and how to reach it (ADR011) — which is
/// what replaced the worker guessing a cluster from output names. Its rules are what keep a generated target
/// both reachable and honest: the fields its type needs, read from levels that can supply them, reached by
/// exchanging a parent's credential rather than holding one.
/// </summary>
[TestClass]
public class TargetGenerationTests
{
    private static ValueReference Read(string written) =>
        ValueVocabulary.TryResolveConnectionReference(written, out var reference, out var error)
            ? reference
            : throw new InvalidOperationException(error);

    private static Dictionary<string, ValueReference> EksConnection(string @namespace = "outputs.namespace") => new()
    {
        [ConnectionFields.ServerUrl] = Read("environment.outputs.cluster_endpoint"),
        [ConnectionFields.CertificateAuthority] = Read("environment.outputs.cluster_ca"),
        [ConnectionFields.ClusterName] = Read("environment.outputs.cluster_name"),
        [ConnectionFields.Region] = Read("environment.slot.dimensions.region"),
        [ConnectionFields.Namespace] = Read(@namespace)
    };

    private static TargetGeneration Eks(
        EnvironmentLevel level = EnvironmentLevel.Slot,
        Dictionary<string, ValueReference>? connection = null) =>
        new(level, ExecutionTargetType.KubernetesCluster, CredentialMethod.EksIamTokenExchange,
            connection ?? EksConnection());

    private static BlueprintArtifactSource Source() =>
        new GitSource("https://example.invalid/modules.git", "v1.0.0", "module");

    private static EnvironmentBlueprint LandingZone() =>
        new(QualifiedName.In("platform", "aws-eks"), BlueprintToolType.Terraform, Guid.CreateVersion7(), null, null);

    private static EnvironmentBlueprintVersion Publish(EnvironmentBlueprint blueprint, BlueprintComposition composition) =>
        blueprint.PublishNewVersion("1.0.0", Source(), null, null, null, null, null, null, composition);

    // ── The mapping ──

    // Why: the exact fields a type and method need is what makes the target reachable — one missing is a
    // rollout that fails far from here, and one extra is a mapping nobody reads.
    [TestMethod]
    public void AMappingMissingAField_IsRefused()
    {
        var connection = EksConnection();
        connection.Remove(ConnectionFields.Namespace);

        var error = Assert.ThrowsExactly<OrchestratorDomainException>(() => Eks(connection: connection));

        Assert.Contains("Missing: namespace", error.Message);
    }

    // Why: a generated target stores nothing — it is what a run built — so the only way to reach it is to
    // exchange its parent's credential. A method that holds material would have nowhere to get it.
    [TestMethod]
    public void AMethodThatHoldsACredential_IsRefused()
    {
        Assert.ThrowsExactly<OrchestratorDomainException>(() => new TargetGeneration(
            EnvironmentLevel.Slot, ExecutionTargetType.KubernetesCluster,
            CredentialMethod.KubeServiceAccountToken, EksConnection()));
    }

    // Why: a foundation's target is shared by every slot, so a field read from one slot would give
    // every slot that slot's answer.
    [TestMethod]
    public void AFoundationTargetReadingASlot_IsRefused()
    {
        var error = Assert.ThrowsExactly<OrchestratorDomainException>(() => Eks(EnvironmentLevel.Foundation));

        Assert.Contains("shared by every slot", error.Message);
    }

    [TestMethod]
    public void TheMapping_ResolvesEachFieldFromTheLevelItNames()
    {
        var context = new TargetGenerationContext(
            "prod", "northwind", "northwind/prod", "prod", "eu-north",
            new Dictionary<string, string> { ["region"] = "eu-north-1" },
            new Dictionary<string, string>
            {
                ["cluster_endpoint"] = "\"https://cluster.example\"",
                ["cluster_ca"] = "\"Q0E=\"",
                ["cluster_name"] = "\"northwind-prod\""
            },
            new Dictionary<string, string> { ["namespace"] = "\"orders-eu-north\"" });

        var (fields, missing) = Eks().Resolve(context);

        Assert.IsEmpty(missing);
        Assert.AreEqual("https://cluster.example", fields[ConnectionFields.ServerUrl]);
        Assert.AreEqual("eu-north-1", fields[ConnectionFields.Region]);
        Assert.AreEqual("orders-eu-north", fields[ConnectionFields.Namespace]);
    }

    // Why: the generation is the one place its fields become a connection. A generated cluster is reached by exchange
    // against its parent's emulator, so a connection built without it would send the exchange to the real provider.
    [TestMethod]
    public void Connect_BuildsTheConnectionFromItsFields_WithTheParentsEmulator()
    {
        // Given
        var context = new TargetGenerationContext(
            "prod", "northwind", "northwind/prod", "prod", "eu-north",
            new Dictionary<string, string> { ["region"] = "eu-north-1" },
            new Dictionary<string, string>
            {
                ["cluster_endpoint"] = "\"https://cluster.example\"",
                ["cluster_ca"] = "\"Q0E=\"",
                ["cluster_name"] = "\"northwind-prod\""
            },
            new Dictionary<string, string> { ["namespace"] = "\"orders-eu-north\"" });
        var parent = new AwsAccountConnection("000000000000", AwsPartition.Aws, "https://floci.invalid:4566", usePathStyle: true);

        // When
        var (connection, unresolved) = Eks().Connect(context, parent);

        // Then
        Assert.IsEmpty(unresolved);
        var cluster = Assert.IsInstanceOfType<KubernetesClusterConnection>(connection);
        Assert.AreEqual("https://cluster.example", cluster.ServerUrl);
        Assert.AreEqual("orders-eu-north", cluster.Namespace);
        Assert.AreEqual(new EksCluster("northwind-prod", "eu-north-1"), cluster.Eks);
        Assert.AreEqual("https://floci.invalid:4566", cluster.EmulatorUrl);
    }

    // Why: an AKS cluster is found by its resource group, not a region. A connection built without it would leave the
    // broker nothing to ask Resource Manager or Entra about, and the rollout would fail far from the cause.
    [TestMethod]
    public void AnAksGeneration_BuildsTheClusterFromItsResourceGroup_WithTheSubscriptionsEmulator()
    {
        // Given
        var generation = new TargetGeneration(
            EnvironmentLevel.Slot, ExecutionTargetType.KubernetesCluster, CredentialMethod.AksAdminCredentialExchange,
            new Dictionary<string, ValueReference>
            {
                [ConnectionFields.ServerUrl] = Read("environment.outputs.cluster_endpoint"),
                [ConnectionFields.CertificateAuthority] = Read("environment.outputs.cluster_ca"),
                [ConnectionFields.ClusterName] = Read("environment.outputs.cluster_name"),
                [ConnectionFields.ResourceGroup] = Read("environment.outputs.resource_group"),
                [ConnectionFields.Namespace] = Read("outputs.namespace")
            });
        var context = new TargetGenerationContext(
            "sandbox", "northwind", "northwind/azure", "sandbox", "westeurope",
            new Dictionary<string, string>(),
            new Dictionary<string, string>
            {
                ["cluster_endpoint"] = "\"https://cluster.example\"",
                ["cluster_ca"] = "\"Q0E=\"",
                ["cluster_name"] = "\"northwind-azure\"",
                ["resource_group"] = "\"northwind-azure\""
            },
            new Dictionary<string, string> { ["namespace"] = "\"orders-westeurope\"" });
        var parent = new AzureSubscriptionConnection(
            "00000000-0000-0000-0000-000000000001", AzureCloud.Public, "https://floci-az.invalid:4577");

        // When
        var (connection, unresolved) = generation.Connect(context, parent);

        // Then
        Assert.IsEmpty(unresolved);
        var cluster = Assert.IsInstanceOfType<KubernetesClusterConnection>(connection);
        Assert.AreEqual(new AksCluster("northwind-azure", "northwind-azure"), cluster.Aks);
        Assert.IsNull(cluster.Eks);
        Assert.AreEqual("https://floci-az.invalid:4577", cluster.EmulatorUrl);
    }

    // Why: an AKS cluster is reached through a subscription. Mapped for an EKS cluster's region, it would be made with
    // nothing the exchange could find it by.
    [TestMethod]
    public void AnAksGeneration_MappingARegion_IsRefused()
    {
        var connection = EksConnection();

        var error = Assert.ThrowsExactly<OrchestratorDomainException>(() => new TargetGeneration(
            EnvironmentLevel.Slot, ExecutionTargetType.KubernetesCluster, CredentialMethod.AksEntraTokenExchange, connection));

        Assert.Contains("Missing: resourceGroup", error.Message);
        Assert.Contains("Not a field of it: region", error.Message);
    }

    // Why: a level that has not produced a field yet leaves the target unmade, and says which — rather than
    // making half a target a rollout would fail against.
    [TestMethod]
    public void AFieldNoLevelProduced_IsReportedRatherThanGuessed()
    {
        var context = new TargetGenerationContext(
            "prod", "northwind", "northwind/prod", "prod", "eu-north",
            new Dictionary<string, string> { ["region"] = "eu-north-1" },
            new Dictionary<string, string>(),
            new Dictionary<string, string>());

        var (_, missing) = Eks().Resolve(context);

        Assert.HasCount(4, missing);
    }

    // Why: the sheet offers only what this lists. A name listed that the generation refuses at its level would be
    // offered and then refused on save; one it reads and does not list could not be picked. A foundation's target is
    // shared by every slot, so nothing of one is offered to it.
    [TestMethod]
    public void EachLevel_IsOfferedTheNamesItsGenerationReads_AndEveryOneIsAccepted()
    {
        // Given
        var version = LandingZone().PublishNewVersion(
            "1.0.0", Source(), null, null,
            [new OutputDeclaration("cluster_endpoint", null, "The API server.", new OwnOutput(false))],
            null, null, null,
            new BlueprintComposition(new TerraformTool(Source()), []),
            dimensions: [new DimensionDefinition("region")],
            slotOutputs: [new OutputDeclaration("namespace", null, null, new OwnOutput(false))]);

        // When
        var foundation = ValueVocabulary.ForTargetGeneration(version, EnvironmentLevel.Foundation).Select(name => name.Name).ToList();
        var slot = ValueVocabulary.ForTargetGeneration(version, EnvironmentLevel.Slot).Select(name => name.Name).ToList();

        // Then
        CollectionAssert.IsSubsetOf(new[] { "outputs.cluster_endpoint", "environment.name" }, foundation);
        Assert.IsFalse(foundation.Any(name => name.StartsWith("environment.slot.", StringComparison.Ordinal)
                                              || name.StartsWith("environment.outputs.", StringComparison.Ordinal)));
        CollectionAssert.IsSubsetOf(
            new[] { "outputs.namespace", "environment.outputs.cluster_endpoint", "environment.slot.name", "environment.slot.dimensions.region" },
            slot);

        foreach (var (level, names) in new[] { (EnvironmentLevel.Foundation, foundation), (EnvironmentLevel.Slot, slot) })
        {
            foreach (var name in names)
            {
                _ = new TargetGeneration(
                    level, ExecutionTargetType.KubernetesCluster, CredentialMethod.EksIamTokenExchange,
                    EksConnection().Keys.ToDictionary(field => field, _ => Read(name)));
            }
        }
    }

    [TestMethod]
    public void OwnOutputs_AreWrittenAsOutputsAndReadBackAsOneKey()
    {
        var reference = Read("outputs.namespace");

        Assert.AreEqual(ValueReferenceScope.Outputs, reference.Type);
        Assert.AreEqual("namespace", Assert.IsInstanceOfType<LevelOutputReference>(reference).Name);
        Assert.AreEqual("outputs.namespace", reference.ToString());
    }

    // ── Which blueprints may carry what ──

    // Why: a target is a place work is deployed into, which an environment is. A component or resource generating
    // one made a rollout's target in that slot whichever was made first, and its teardown took away a target other
    // work stood on. A blueprint loaded by id is asked as an environment's only once it is one, and one that is not
    // is refused saying what it is.
    [TestMethod]
    [DataRow(BlueprintType.Resource)]
    [DataRow(BlueprintType.Component)]
    public void OnlyAnEnvironmentBlueprint_GeneratesTargets(BlueprintType type)
    {
        // Given
        var workload = Blueprint.For(
            type, QualifiedName.In("platform", "web"), BlueprintToolType.Helm, Guid.CreateVersion7(), null, null);

        // When
        var refusal = Assert.ThrowsExactly<OrchestratorDomainException>(() =>
            EnvironmentBlueprint.Of(workload, "generates execution targets"));

        // Then
        Assert.Contains($"'platform/web' is a {type} blueprint.", refusal.Message);
        Assert.Contains("Only an environment blueprint generates execution targets.", refusal.Message);
        Assert.HasCount(1, Publish(LandingZone(), new BlueprintComposition(null, [Eks()])).GeneratesTargets);
    }

    // Why: one generation per type is what keeps deploying into a slot a lookup rather than a choice.
    [TestMethod]
    public void TwoTargetsOfOneType_AreRefused()
    {
        var blueprint = LandingZone();

        Assert.ThrowsExactly<OrchestratorDomainException>(() => Publish(
            blueprint, new BlueprintComposition(null, [Eks(), Eks()])));
    }

    // Why: the slot level and the targets are content — changing either is a different version, and a version
    // pinned by an environment must not move under it.
    [TestMethod]
    public void TheSlotLevelAndTheTargets_ArePartOfTheContentHash()
    {
        var plain = Publish(LandingZone(), BlueprintComposition.None);
        var composed = Publish(LandingZone(),
            new BlueprintComposition(new TerraformTool(Source()), [Eks()]));

        Assert.AreNotEqual(plain.ContentHash, composed.ContentHash);
        Assert.IsTrue(composed.HasSlotLevel);
        Assert.IsNotNull(composed.SlotTool);
        Assert.IsNull(plain.SlotTool);
    }

    // ── Generated targets ──

    private static ExecutionTarget Account() =>
        ExecutionTarget.Register(QualifiedName.In("platform", "aws-prod"),
            new AwsAccountConnection("000000000001"),
            AccountKey(),
            [AccountOwner],
            AccountOwner, null, ["pci-dss"], null, null);

    private static readonly Guid AccountOwner = Guid.CreateVersion7();

    private static Credential AccountKey() =>
        Credential.Register(QualifiedName.In("platform", "aws-keys"),
            new AwsAccessKeyIdentity("AKIAEXAMPLE"),
            new ProtectedSecret("ciphertext", "purpose", DateTimeOffset.UtcNow), AccountOwner, null, null);

    private static KubernetesClusterConnection Cluster(string @namespace = "orders") =>
        new("https://cluster.example", "Q0E=", @namespace, eks: new EksCluster("northwind-prod", "eu-north-1"));

    private static ExecutionTarget Generate(ExecutionTarget parent) =>
        ExecutionTarget.Generate(
            QualifiedName.In("northwind", "prod-eu-north-kubernetes"),
            CredentialMethod.EksIamTokenExchange, Cluster(), parent,
            EntityRef.To("environment", Guid.CreateVersion7()), Guid.CreateVersion7(), "eu-north",
            Guid.CreateVersion7(), null, null);

    [TestMethod]
    public void AGeneratedTarget_IsReachedThroughItsParentAndCarriesItsCapabilities()
    {
        var parent = Account();

        var target = Generate(parent);

        Assert.IsTrue(target.IsGenerated);
        Assert.AreEqual(parent.ToRef(), target.Generated!.Parent);
        Assert.AreEqual(CredentialMethod.EksIamTokenExchange, target.Method);
        Assert.IsTrue(target.HasCapability("pci-dss"));
        Assert.IsNotEmpty(target.DomainEvents!.OfType<ExecutionTargetGeneratedDomainEvent>());
    }

    // Why: an EKS token is minted from an AWS session, so the parent has to be the account the cluster
    // was built in — anything else has no session to exchange.
    [TestMethod]
    public void AParentOfTheWrongType_IsRefused()
    {
        var notAnAccount = ExecutionTarget.Generate(
            QualifiedName.In("northwind", "a"),
            CredentialMethod.EksIamTokenExchange, Cluster(), Account(),
            EntityRef.To("environment", Guid.CreateVersion7()), Guid.CreateVersion7(), null,
            Guid.CreateVersion7(), null, null);

        Assert.ThrowsExactly<OrchestratorDomainException>(() => Generate(notAnAccount));
    }

    // Why: a rebuilt level republishes where its cluster is, and the same target follows — nothing keyed
    // on a run, so rebuilding never mints a second target.
    [TestMethod]
    public void ARebuiltLevel_MovesTheSameTarget()
    {
        var target = Generate(Account());
        var id = target.Id;

        target.SyncGenerated(Cluster("orders-v2"), null);

        Assert.AreEqual(id, target.Id);
        Assert.AreEqual("orders-v2", ((KubernetesClusterConnection)target.Connection).Namespace);
    }
}
