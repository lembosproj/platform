using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Environment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Delivery;

/// <summary>
/// An environment names a set of targets, each under the key a module asks for it by — and a slot names its own in
/// place of one, or beside them (ADR011).
/// </summary>
[TestClass]
public class EnvironmentTargetSetTests
{
    private static EntityRef ATarget() => EntityRef.To(InfrastructureEntityTypes.ExecutionTarget, Guid.CreateVersion7());

    private static EntityRef ABlueprintVersion() => EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7());

    private static Environment AnEnvironment() =>
        new(QualifiedName.In("payments", "prod"), EnvironmentType.Dedicated, EnvironmentStage.Production, Guid.CreateVersion7(), null, null);

    private static EnvironmentTarget Aws(EntityRef target, string? alias = null, string? region = null) =>
        new(target, ExecutionTargetType.AwsAccount, alias, region);

    private static SlotDefinition Slot(string name, params EnvironmentTarget[] targets) =>
        new(name, [SlotDimension.Of("region", name)], null, targets);

    private static (Environment Environment, EnvironmentVersion Draft) Draft(EntityRef account, bool crossTarget = false, params SlotDefinition[] slots)
    {
        var environment = AnEnvironment();
        var draft = environment.DraftNewVersion(
            "1.0.0", ABlueprintVersion(), Hosting.On(account), null, crossTarget, slots, null, null, null, null);

        return (environment, draft);
    }

    // ── The entry ──

    // Why: an Azure or a cluster provider is configured for no region, so a pin there would be a value nothing reads
    // while the author believed it decided where things go.
    [TestMethod]
    public void ARegionOnAProviderThatTakesNone_IsRefused_PointingAtTheSlotsRegion()
    {
        var pin = () => new EnvironmentTarget(ATarget(), ExecutionTargetType.AzureSubscription, region: "westeurope");

        Assert.Contains("environment.slot.dimensions.region", Assert.ThrowsExactly<OrchestratorDomainException>(pin).Message);
    }

    [TestMethod]
    public void ARegionOnAnAccount_IsPinned()
    {
        Assert.AreEqual("us-east-1", Aws(ATarget(), "us_east_1", " us-east-1 ").Region);
    }

    [TestMethod]
    public void AKey_IsReadAsAModuleWritesIt_AndAnUnknownProviderIsRefusedNamingTheProviders()
    {
        Assert.AreEqual(new TargetKey(ExecutionTargetType.AwsAccount, "network"), TargetKey.Parse("aws.network"));
        Assert.Contains("aws, azure", Assert.ThrowsExactly<OrchestratorDomainException>(() => TargetKey.Parse("godaddy")).Message);
    }

    // Why: a key is built in more places than it is parsed — a blueprint's state, a module's requirement, an entry — and
    // an alias Terraform would refuse would surface only as a provider block a run cannot write.
    [TestMethod]
    public void AKeyWithAnAliasTerraformRefuses_IsRefusedWhereverItIsBuilt()
    {
        var key = () => new TargetKey(ExecutionTargetType.AwsAccount, "us east");

        Assert.Contains("not a Terraform name", Assert.ThrowsExactly<OrchestratorDomainException>(key).Message);
    }

    // ── The set ──

    // Why: two entries under one key would give a module two answers for one provider configuration.
    [TestMethod]
    public void TwoTargetsUnderOneKey_AreRefused()
    {
        // Given
        var (environment, draft) = Draft(ATarget());
        environment.SetDraftTarget(draft.Id, null, Aws(ATarget(), "network"), null);

        // When
        var again = () => environment.SetDraftTarget(draft.Id, null, Aws(ATarget(), "network"), null);

        // Then
        Assert.Contains("aws.network", Assert.ThrowsExactly<OrchestratorDomainException>(again).Message);
        Assert.HasCount(2, draft.Targets);
    }

    // Why: no entry is special, so any may be replaced under its key — the account a level keeps its state in included,
    // which is the blueprint's to name by key and the environment's to answer.
    [TestMethod]
    public void AnyEntry_IsReplacedUnderItsKey()
    {
        // Given
        var (environment, draft) = Draft(ATarget());
        var other = ATarget();

        // When
        environment.SetDraftTarget(draft.Id, TargetKey.Parse("aws"), Aws(other), null);

        // Then
        Assert.AreEqual(other, draft.Targets.Single().TargetRef);
    }

    // Why: a version runs somewhere, which is why a draft is started on a target; removing the last would leave a
    // draft that could only be refused at publish, for a reason the author made a step before.
    [TestMethod]
    public void TheLastTarget_CannotBeRemoved_AndAnyOtherCan()
    {
        // Given
        var (environment, draft) = Draft(ATarget());
        environment.SetDraftTarget(draft.Id, null, Aws(ATarget(), "network"), null);

        // When
        environment.RemoveDraftTarget(draft.Id, TargetKey.Parse("aws"), null);
        var last = () => environment.RemoveDraftTarget(draft.Id, TargetKey.Parse("aws.network"), null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(last);
        Assert.AreEqual("aws.network", draft.Targets.Single().Key.ToString());
    }

    // ── A slot's own ──

    // Why: a slot moves to another account by naming one under the version's key, and reaches a key of its own beside
    // the version's — what its runs reach is the overlay, worked out once here rather than by every reader.
    [TestMethod]
    public void ASlotsTargets_TakeThePlaceOfTheVersionsUnderTheirKey_OrAddOne()
    {
        // Given
        var (home, network, eu, dns) = (ATarget(), ATarget(), ATarget(), ATarget());
        var (environment, draft) = Draft(home, crossTarget: true, Slot("eu", Aws(eu), Aws(dns, "dns")), Slot("us"));
        environment.SetDraftTarget(draft.Id, null, Aws(network, "network"), null);

        // When
        var euTargets = draft.EffectiveTargetsFor(draft.FindSlot("eu")!);
        var usTargets = draft.EffectiveTargetsFor(draft.FindSlot("us")!);

        // Then
        Assert.AreEqual(eu, draft.EffectiveTargetFor(draft.FindSlot("eu")!, TargetKey.Parse("aws"))!.TargetRef);
        Assert.AreSequenceEqual(["aws", "aws.dns", "aws.network"], [.. euTargets.Select(target => target.Key.ToString())]);
        Assert.AreEqual(home, draft.EffectiveTargetFor(draft.FindSlot("us")!, TargetKey.Parse("aws"))!.TargetRef);
        Assert.HasCount(2, usTargets);
    }

    // ── What answers a key ──

    // Why: publishing and a run ask the same question of a slot — which keys does nothing answer — and a cluster the
    // blueprint builds is the one answer that is not an entry. Asked of the version, so the two cannot disagree.
    [TestMethod]
    public void Unanswered_IsEachKeyNoEntryNames_WhereABuiltClusterAnswersKubernetes()
    {
        // Given
        var (_, draft) = Draft(ATarget());
        var slot = draft.Slots.Single();
        TargetKey[] needs = [TargetKey.Parse("aws"), TargetKey.Parse("aws.dns"), TargetKey.Cluster];

        // When
        var building = draft.Unanswered(slot, needs, buildsCluster: true).Select(key => key.ToString()).ToList();
        var notBuilding = draft.Unanswered(slot, needs, buildsCluster: false).Select(key => key.ToString()).ToList();

        // Then
        Assert.AreSequenceEqual(["aws.dns"], building);
        Assert.AreSequenceEqual(["aws.dns", "kubernetes"], notBuilding);
    }

    // Why: a generated cluster is reached by exchanging its parent's credential, and the parent is the account the
    // module built it in — the slot's own for that provider, whatever else the slot names beside it.
    [TestMethod]
    public void AGeneratedTarget_IsExchangedThroughTheSlotsUnaliasedAccount()
    {
        // Given
        var (account, network) = (ATarget(), ATarget());
        var (environment, draft) = Draft(account);
        environment.SetDraftTarget(draft.Id, null, Aws(network, "network"), null);

        // When
        var parent = draft.ExchangedThrough(draft.Slots.Single(), CredentialMethod.EksIamTokenExchange);

        // Then
        Assert.AreEqual(account, parent!.TargetRef);
    }

    // Why: a foundation run reaches the accounts its slots reach; two slots reaching different ones cannot
    // share a landing zone, however alike their dimensions.
    [TestMethod]
    public void SlotsReachingDifferentTargets_ResolveToSeparateLandingZones()
    {
        // Given
        var (environment, draft) = Draft(ATarget(), crossTarget: true,
            new SlotDefinition("a", [SlotDimension.Of("tier", "x")]),
            new SlotDefinition("b", [SlotDimension.Of("tier", "x")], null, [Aws(ATarget(), "dns")]));

        // When
        var groupings = draft.GroupSlotsByFoundation();

        // Then
        Assert.HasCount(2, groupings);
    }
}
