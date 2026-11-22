using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.SeedWork;
using Environment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Delivery;

/// <summary>
/// Where a run of a blueprint level goes in a slot: the target under the key the level runs under, or the cluster the
/// environment's blueprint built for it (ADR011).
/// </summary>
[TestClass]
public class RunTargetResolverTests
{
    private static EntityRef ATarget() => EntityRef.To(InfrastructureEntityTypes.ExecutionTarget, Guid.CreateVersion7());

    private static readonly TerraformTool KeepsStateInAws = new(version: "1.9.8", state: new S3State(TargetKey.Parse("aws")));

    private static (EnvironmentVersion Version, SlotDefinition Slot) Version(params EnvironmentTarget[] targets)
    {
        var environment = new Environment(
            QualifiedName.In("payments", "prod"), EnvironmentType.Dedicated, EnvironmentStage.Production, Guid.CreateVersion7(), null, null);
        var version = environment.PublishNewVersion(
            "1.0.0", EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()), targets, null, false, [new SlotDefinition("eu", [SlotDimension.Of("region", "eu-west-1")])],
            null, null, null, null);

        return (version, version.Slots.Single());
    }

    private static ToolTargetResolution Resolve(
        EnvironmentVersion version, SlotDefinition slot, BlueprintTool tool, bool buildsCluster = false,
        params GeneratedTarget[] generated) =>
        ToolTargetResolver.Resolve("payments/prod", slot, version.EffectiveTargetsFor(slot), tool, buildsCluster, generated);

    // Why: the key is the level's to say and the account the environment's; a module run goes where its state lives,
    // never where some other entry happens to be listed first.
    [TestMethod]
    public void AModule_GoesToTheTargetUnderItsStateKey()
    {
        // Given
        var (account, state) = (ATarget(), ATarget());
        var (version, slot) = Version(Hosting.Entry(account), new EnvironmentTarget(state, ExecutionTargetType.AwsAccount, "state"));

        // When
        var underAws = Resolve(version, slot, KeepsStateInAws);
        var underState = Resolve(version, slot, new TerraformTool(state: new S3State(TargetKey.Parse("aws.state"))));

        // Then
        Assert.AreEqual(account, underAws.Target);
        Assert.AreEqual(state, underState.Target);
    }

    [TestMethod]
    public void AKeyTheSlotDoesNotAnswer_IsRefused_NamingItAndWhy()
    {
        var (version, slot) = Version(Hosting.Entry(ATarget()));

        var refused = Resolve(version, slot, new TerraformTool(state: new S3State(TargetKey.Parse("aws.state"))));

        Assert.IsNull(refused.Target);
        Assert.Contains("names no target for aws.state: its blueprint keeps its state under aws.state", refused.Refusal!);
    }

    // Why: a chart on an environment whose blueprint builds a cluster goes to that cluster — the slot level's own over
    // the foundation's — and only one reached through the slot's own account, never another slot group's.
    [TestMethod]
    public void AChart_GoesToTheClusterBuiltForItsSlot_ReachedThroughItsOwnAccount()
    {
        // Given
        var (account, elsewhere) = (ATarget(), ATarget());
        var (version, slot) = Version(Hosting.Entry(account));
        GeneratedTarget Cluster(string? slotName, EntityRef parent) =>
            new(ATarget(), ExecutionTargetType.KubernetesCluster, slotName, parent, CredentialMethod.EksIamTokenExchange);

        var shared = Cluster(null, account);
        var own = Cluster("eu", account);

        // When
        var withOwn = Resolve(version, slot, new HelmTool(version: null), buildsCluster: true, shared, own, Cluster("eu", elsewhere));
        var withShared = Resolve(version, slot, new HelmTool(version: null), buildsCluster: true, shared);
        var notYet = Resolve(version, slot, new HelmTool(version: null), buildsCluster: true, Cluster(null, elsewhere));

        // Then
        Assert.AreEqual(own.TargetRef, withOwn.Target);
        Assert.AreEqual(shared.TargetRef, withShared.Target);
        Assert.Contains("has not built it there", notYet.Refusal!);
    }

    [TestMethod]
    public void AChart_OnAnEnvironmentBuildingNoCluster_GoesToTheClusterItNames()
    {
        var cluster = ATarget();
        var (version, slot) = Version(Hosting.Entry(ATarget()), new EnvironmentTarget(cluster, ExecutionTargetType.KubernetesCluster));

        Assert.AreEqual(cluster, Resolve(version, slot, new HelmTool(version: null)).Target);
    }

    // ── What its module is given ──

    private static TerraformTool Reading(params ProviderRequirement[] requirements) =>
        new(version: "1.9.8", providers: new ProvidersRead("oci://ghcr.io/acme/modules/network:1.0.0", "sha256:abc", requirements),
            state: new S3State(TargetKey.Parse("aws")));

    // Why: a module's every provider configuration is given a target when the run is asked for, so its plan and its
    // apply reach the same accounts — and a provider that takes a region is given the pin, else the slot's own.
    [TestMethod]
    public void EachProviderTheModuleNeeds_IsGivenItsTarget_AndARegionWhereItTakesOne()
    {
        // Given
        var (account, dns) = (ATarget(), ATarget());
        var (version, slot) = Version(
            Hosting.Entry(account), new EnvironmentTarget(dns, ExecutionTargetType.AwsAccount, "dns", "us-east-1"));
        var tool = Reading(
            ProviderRequirement.For("aws", "hashicorp/aws"),
            ProviderRequirement.For("aws", "hashicorp/aws", "dns"),
            ProviderRequirement.For("random", "hashicorp/random"));

        // When
        var providers = Resolve(version, slot, tool).Providers;

        // Then
        Assert.AreSequenceEqual(["aws", "aws.dns"], [.. providers.Select(provider => provider.ToString())]);
        Assert.AreEqual(account, providers[0].TargetRef);
        Assert.AreEqual("eu-west-1", providers[0].Region);
        Assert.AreEqual(dns, providers[1].TargetRef);
        Assert.AreEqual("us-east-1", providers[1].Region);
    }

    // Why: Terraform refuses to override a module's own provider configuration, so one handed it anyway would fail
    // every run of the module at init.
    [TestMethod]
    public void AProviderTheModuleConfiguresItself_IsHandedNothing()
    {
        var (version, slot) = Version(Hosting.Entry(ATarget()));

        var resolved = Resolve(version, slot, Reading(
            ProviderRequirement.For("aws", "hashicorp/aws"),
            ProviderRequirement.For("kubernetes", "hashicorp/kubernetes", configuredByModule: true)));

        Assert.AreSequenceEqual(["aws"], [.. resolved.Providers.Select(provider => provider.ToString())]);
    }

    [TestMethod]
    public void AProviderTheSlotDoesNotAnswer_IsRefused_NamingIt()
    {
        var (version, slot) = Version(Hosting.Entry(ATarget()));

        var refused = Resolve(version, slot, Reading(ProviderRequirement.For("aws", "hashicorp/aws", "dns")));

        Assert.IsNull(refused.Target);
        Assert.Contains("names no target for aws.dns: its blueprint calls a module that needs aws.dns", refused.Refusal!);
    }

    // Why: a key bound once keeps its target; a run reaching what the version names now instead would build in an
    // account other than the one what stands there was built in.
    [TestMethod]
    public void WhatTheSlotIsBoundTo_WinsOverWhatItsVersionNamesNow()
    {
        // Given
        var (bound, named) = (ATarget(), ATarget());
        var (version, slot) = Version(Hosting.Entry(named));
        var instance = new SlotInstance(
            EntityRef.To(DeliveryEntityTypes.Environment, Guid.CreateVersion7()), slot.Name,
            EnvironmentDesiredState.For(version, slot), Guid.CreateVersion7(), null);
        instance.BindTargets(Hosting.On(bound), null);

        // When
        var resolved = ToolTargetResolver.Resolve(
            "payments/prod", slot, instance.Reaching(version.EffectiveTargetsFor(slot)), KeepsStateInAws, false, []);

        // Then
        Assert.AreEqual(bound, resolved.Target);
    }

    [TestMethod]
    public void AModuleReachingNothing_WhoseStateLembosKeeps_GoesToNoTarget()
    {
        var (version, slot) = Version(Hosting.Entry(ATarget()));

        var resolution = Resolve(version, slot, new TerraformTool(version: "1.9.8"));

        Assert.IsFalse(resolution.IsRefused);
        Assert.IsNull(resolution.Target);
        Assert.IsEmpty(resolution.Providers);
    }

    // Why: Lembos keeps the state wherever the module reaches, so the run goes to the account its module reaches first —
    // the unaliased one, whatever order the module wrote them in.
    [TestMethod]
    public void AModuleWhoseStateLembosKeeps_RunsUnderTheFirstTargetItReaches()
    {
        // Given
        var (home, network) = (ATarget(), ATarget());
        var (version, slot) = Version(Hosting.Entry(home), new EnvironmentTarget(network, ExecutionTargetType.AwsAccount, "network"));
        var tool = new TerraformTool(version: "1.9.8", providers: new ProvidersRead(
                "oci://ghcr.io/acme/modules/network:1.0.0", "sha256:abc",
                [ProviderRequirement.For("aws", "hashicorp/aws", "network"), ProviderRequirement.For("aws", "hashicorp/aws")]));

        // When
        var resolution = Resolve(version, slot, tool);

        // Then
        Assert.AreEqual(home, resolution.Target);
        Assert.HasCount(2, resolution.Providers);
    }
}
