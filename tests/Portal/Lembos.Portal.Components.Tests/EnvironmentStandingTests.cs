using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Platform.Environments;

namespace Lembos.Portal.Components.Tests;

/// <summary>
/// How the environment page reads an environment: its slots, what wants attention, and what its runs last did.
/// </summary>
/// <remarks>
/// This was a hundred private members of the page, held still only by review. Out of the page it can be tested
/// against an environment built to say exactly one thing.
/// </remarks>
[TestClass]
public class EnvironmentStandingTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 3, 12, 0, 0, TimeSpan.Zero);

    // ── Building an environment ──

    private static IGetEnvironment_Environment_Instances Instance(
        string slot,
        HealthStatus health = HealthStatus.Healthy,
        bool outOfDate = false,
        InstanceLifecycle lifecycle = InstanceLifecycle.Live,
        Guid? target = null,
        bool standing = true) =>
        Stub.Of<IGetEnvironment_Environment_Instances>(new
        {
            Id = Guid.CreateVersion7(),
            SlotName = slot,
            Lifecycle = lifecycle,
            IsOutOfDate = outOfDate,
            IsLive = lifecycle == InstanceLifecycle.Live,
            IsStanding = standing && lifecycle == InstanceLifecycle.Live,
            Observed = Stub.Of<IGetEnvironment_Environment_Instances_Observed>(new { Health = health }),
            Targets = target is { } id
                ? (IReadOnlyList<IGetEnvironment_Environment_Instances_Targets>)
                [
                    Stub.Of<IGetEnvironment_Environment_Instances_Targets>(new
                    {
                        Key = "aws",
                        TargetId = id,
                        Target = Stub.For<IEnvironmentTargetFields>(
                            nameof(IEnvironmentTargetFields.Target), new { Id = id, QualifiedName = $"target-{id}" })
                    })
                ]
                : []
        });

    private static IGetEnvironment_Environment_EffectiveVersion_Slots Declared(
        string name, params (string Name, string Json)[] overrides) =>
        Stub.Of<IGetEnvironment_Environment_EffectiveVersion_Slots>(new
        {
            Name = name,
            OutputOverrides = overrides.Length == 0
                ? null
                : (IReadOnlyList<IGetEnvironment_Environment_EffectiveVersion_Slots_OutputOverrides>)
                [
                    .. overrides.Select(over => Stub.Of<IGetEnvironment_Environment_EffectiveVersion_Slots_OutputOverrides>(
                        new { over.Name, over.Json }))
                ]
        });

    private static IGetEnvironment_Environment_EffectiveVersion Version(
        IReadOnlyList<IGetEnvironment_Environment_EffectiveVersion_Slots>? slots = null,
        IReadOnlyList<(string Name, string Json)>? outputs = null) =>
        Stub.Of<IGetEnvironment_Environment_EffectiveVersion>(new
        {
            VersionTag = "1.0.0",
            Slots = slots ?? [],
            DeclaredOutputs = (IReadOnlyList<IGetEnvironment_Environment_EffectiveVersion_DeclaredOutputs>)
            [
                .. (outputs ?? []).Select(output => Stub.Of<IGetEnvironment_Environment_EffectiveVersion_DeclaredOutputs>(
                    new { output.Name, output.Json }))
            ]
        });

    private static EnvironmentStanding Standing(
        IGetEnvironment_Environment_EffectiveVersion? version,
        IReadOnlyList<IGetEnvironment_Environment_Instances>? instances = null,
        DateTimeOffset? foundationDeployedAt = null)
    {
        var environment = Stub.Of<IGetEnvironment_Environment>(new
        {
            Id = Guid.CreateVersion7(),
            EffectiveVersion = version,
            Instances = instances ?? [],
            Foundation = foundationDeployedAt is { } deployedAt
                ? Stub.Of<IGetEnvironment_Environment_Foundation>(new
                {
                    Deployment = Stub.For<IFoundationInstanceFields>(
                        nameof(IFoundationInstanceFields.Deployment), new { DeployedAt = deployedAt })
                })
                : null
        });

        return new EnvironmentStanding(environment);
    }

    // ── Slots ──

    // Why: either half alone hides a state worth reaching — a declared slot nothing has built, and a built one
    // the version stopped declaring — and the one that wants looking at should not be the eleventh row.
    [TestMethod]
    public void SlotsAreTheDeclaredAndTheBuilt_TheUnwellFirst()
    {
        var standing = Standing(
            Version([Declared("de"), Declared("se"), Declared("fr")]),
            [Instance("de"), Instance("se", health: HealthStatus.Degraded), Instance("legacy")]);

        Assert.AreSequenceEqual(
            ["se", "de", "legacy", "fr"], [.. standing.SlotRows.Select(row => row.Name)]);
        Assert.IsNull(standing.SlotRows.Single(row => row.Name == "fr").Instance);
    }

    // Why: a version naming no slot means the single undivided slot, so it declares whatever stands — and an
    // environment with nothing published declares nothing.
    [TestMethod]
    public void AVersionNamingNoSlot_DeclaresEverySlot_AndNoVersionDeclaresNone()
    {
        Assert.IsTrue(Standing(Version()).IsDeclared("default"));
        Assert.IsTrue(Standing(Version([Declared("de")])).IsDeclared("DE"));
        Assert.IsFalse(Standing(Version([Declared("de")])).IsDeclared("se"));
        Assert.IsFalse(Standing(null).IsDeclared("de"));
    }

    // Why: the band never repeats the count beside it, and tells "unwell" from "not built yet".
    [TestMethod]
    public void TheSlotsNote_SaysWhatIsNotable_OrThatNothingIs()
    {
        Assert.AreEqual("all well", Standing(Version(), [Instance("de")]).SlotsNote);
        Assert.AreEqual("all want attention", Standing(Version(), [Instance("de", outOfDate: true)]).SlotsNote);
        Assert.AreEqual("1 want attention",
            Standing(Version(), [Instance("de", outOfDate: true), Instance("se")]).SlotsNote);
        Assert.AreEqual("none standing", Standing(Version([Declared("de")])).SlotsNote);
    }

    // Why: a slot with only the shared landing zone built — its own plan rejected on a first version — read as
    // out of date, "wants attention", where what is true is that it does not stand yet.
    [TestMethod]
    public void ASlotLiveOnTheLandingZoneOnly_IsNotStanding_NotOutOfDate()
    {
        Assert.AreEqual("1 not standing",
            Standing(Version([Declared("de"), Declared("se")]), [Instance("de"), Instance("se", outOfDate: true, standing: false)]).SlotsNote);
    }

    // Why: one name where the slots disagree would be a false summary of two.
    [TestMethod]
    public void WhereWorkRuns_IsNamedOnlyWhenEverySlotAgrees()
    {
        var shared = Guid.CreateVersion7();

        Assert.AreEqual($"target-{shared}",
            Standing(Version(), [Instance("de", target: shared), Instance("se", target: shared)]).BoundTargetFigure);
        Assert.AreEqual("per slot",
            Standing(Version(), [Instance("de", target: shared), Instance("se", target: Guid.CreateVersion7())]).BoundTargetFigure);
        Assert.AreEqual("not built yet", Standing(Version()).BoundTargetFigure);
    }

    // ── What was built ──

    // Why: when a slot was built is when what stands there was deployed, whatever built it — a run or a workflow's group
    // — and a slot with no level of its own stands on the foundation.
    [TestMethod]
    public void WhenASlotWasBuilt_IsWhenWhatStandsThereWasDeployed_OrTheFoundationWhereItHasNoLevel()
    {
        var deployedAt = Now.AddHours(-2);
        var foundationDeployedAt = Now.AddHours(-5);
        var own = Stub.Of<IGetEnvironment_Environment_Instances>(new
        {
            SlotName = "de",
            Targets = (IReadOnlyList<IGetEnvironment_Environment_Instances_Targets>)[],
            Deployment = Stub.Of<IGetEnvironment_Environment_Instances_Deployment>(new { DeployedAt = deployedAt })
        });

        var standing = Standing(Version(), [own, Instance("se")], foundationDeployedAt: foundationDeployedAt);

        Assert.AreEqual(deployedAt, standing.BuiltAt("de"));
        Assert.AreEqual(foundationDeployedAt, standing.BuiltAt("se"));
        Assert.IsNull(Standing(Version(), [Instance("se")]).BuiltAt("se"));
    }
}
