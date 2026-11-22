using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Delivery;

/// <summary>
/// Whether a component or resource version may land in an environment: built from an environment blueprint it
/// names, with every name it reads answered there — checked against the blueprint version the environment pins
/// (ADR014).
/// </summary>
[TestClass]
public class EnvironmentFitTests
{
    private static readonly EntityRef ATarget =
        EntityRef.To(InfrastructureEntityTypes.ExecutionTarget, Guid.CreateVersion7());

    private static readonly EntityRef ACluster =
        EntityRef.To(InfrastructureEntityTypes.ExecutionTarget, Guid.CreateVersion7());

    private static BlueprintArtifactSource GitSource() =>
        new GitSource("https://github.com/acme/blueprints", "main");

    private static EnvironmentBlueprint CreateZone() =>
        new(QualifiedName.In("platform", "zone"), BlueprintToolType.Terraform, Guid.CreateVersion7(), null, null);

    private static WorkloadBlueprintVersion Reader(Guid? runsOn, params string[] reads)
    {
        var web = new ComponentBlueprint(
            QualifiedName.In("platform", "web"), BlueprintToolType.Helm, Guid.CreateVersion7(), null, null);

        return web.DraftNewVersion(
            "1.0.0", GitSource(), null, null, null,
            inputs: [.. reads.Select(name => Declare.Reads(name, $"environment.outputs.{name}"))],
            runsOn: runsOn is { } id ? [id] : []);
    }

    private static EnvironmentVersion EnvironmentBuiltFrom(
        BlueprintVersion? blueprintVersion,
        IEnumerable<EnvironmentOutput>? declared = null,
        IEnumerable<SlotDefinition>? slots = null) =>
        new(Guid.CreateVersion7(), "1.0.0",
            blueprintVersion is null
                ? EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7())
                : EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, blueprintVersion.Id),
            [Hosting.Entry(ATarget), Hosting.Entry(ACluster, ExecutionTargetType.KubernetesCluster)], null, false, slots,
            declared, null, null, null);

    private static IReadOnlyList<string> Problems(
        WorkloadBlueprintVersion reader,
        EnvironmentVersion environment,
        Blueprint? zone,
        EnvironmentBlueprintVersion? blueprintVersion,
        params string[] slots) =>
        EnvironmentFit.Problems(new EnvironmentFit.Placement(
            "'platform/web@1.0.0'", reader, "prod", environment,
            zone is null || blueprintVersion is null ? null : (zone.Id, zone.Name.ToString(), blueprintVersion),
            slots));

    // Why: a version that names no environment blueprint reads nothing an environment defines, so nothing an
    // environment could lack keeps it out.
    [TestMethod]
    public void AVersionNamingNoEnvironmentBlueprint_FitsAnywhere()
    {
        var reader = Reader(runsOn: null);

        Assert.IsEmpty(Problems(reader, EnvironmentBuiltFrom(null), null, null));
    }

    // Why: a version designed against landing zones promises nothing about an environment built from no
    // landing zone at all, or from one it never named.
    [TestMethod]
    public void AnEnvironmentBlueprintTheVersionDoesNotName_IsRefused()
    {
        // Given
        var zone = CreateZone();
        var blueprintVersion = zone.DraftNewVersion("1.0.0", GitSource(), null, null, null);
        var reader = Reader(Guid.CreateVersion7());

        // When / Then
        Assert.Contains("built from none", Problems(reader, EnvironmentBuiltFrom(null), null, null).Single());
        Assert.Contains(
            "does not name", Problems(reader, EnvironmentBuiltFrom(blueprintVersion), zone, blueprintVersion).Single());
    }

    // Why: the run would find the name missing, and the module's default — or a failed plan — would stand in front
    // of whoever deployed next.
    [TestMethod]
    public void ANameTheEnvironmentDoesNotPublish_IsRefusedWithTheName()
    {
        // Given
        var zone = CreateZone();
        var blueprintVersion = zone.DraftNewVersion(
            "1.0.0", GitSource(), null, null, null, outputs: [new OutputDeclaration("cluster_name")]);
        var reader = Reader(zone.Id, "cluster_name", "ingress_domain");

        // When
        var problems = Problems(reader, EnvironmentBuiltFrom(blueprintVersion), zone, blueprintVersion);

        // Then
        Assert.Contains("environment.outputs.ingress_domain", problems.Single());
        Assert.IsFalse(problems.Single().Contains("cluster_name", StringComparison.Ordinal));
    }

    // Why: a dimension the environment's blueprint version does not require may be missing from its slots, and the read
    // would fall back to the module's default there.
    [TestMethod]
    public void ADimensionTheBlueprintVersionDoesNotRequire_IsRefusedWithTheName()
    {
        // Given
        var zone = CreateZone();
        var blueprintVersion = zone.DraftNewVersion(
            "1.0.0", GitSource(), null, null, null, dimensions: [new DimensionDefinition("region")]);
        var web = new ComponentBlueprint(
            QualifiedName.In("platform", "web"), BlueprintToolType.Helm, Guid.CreateVersion7(), null, null);
        var reader = web.DraftNewVersion(
            "1.0.0", GitSource(), null, null, null,
            inputs:
            [
                Declare.Reads("region", "environment.slot.dimensions.region"),
                Declare.Reads("country", "environment.slot.dimensions.country")
            ],
            runsOn: [zone.Id]);

        // When
        var problems = Problems(reader, EnvironmentBuiltFrom(blueprintVersion), zone, blueprintVersion);

        // Then
        Assert.Contains("environment.slot.dimensions.country", problems.Single());
        Assert.IsFalse(problems.Single().Contains("dimensions.region", StringComparison.Ordinal));
    }

    // Why: a name has three sources a run reads — the foundation's outputs, what the environment declares, and a
    // fallback — and refusing one any of them answers would refuse a placement that resolves.
    [TestMethod]
    public void ANameAnsweredByTheEnvironmentOrAFallback_Fits()
    {
        // Given
        var zone = CreateZone();
        var blueprintVersion = zone.DraftNewVersion(
            "1.0.0", GitSource(), null, null, null, outputs: [new OutputDeclaration("ingress_class")]);
        zone.SetDraftOutputFallback(blueprintVersion.Id, "ingressClassName", "outputs.ingress_class", null);
        var reader = Reader(zone.Id, "ingressClassName", "tier", "region_code");

        var environment = EnvironmentBuiltFrom(
            blueprintVersion,
            declared: [new EnvironmentOutput("tier", "\"small\"")],
            slots: [new SlotDefinition("eu", null, [new EnvironmentOutput("region_code", "\"eu\"")])]);

        // When / Then
        Assert.IsEmpty(Problems(reader, environment, zone, blueprintVersion, "eu"));
    }

    // Why: a slot's own declaration answers for that slot alone; another slot without one is still missing it.
    [TestMethod]
    public void ANameOnlyOneSlotDeclares_IsMissingInTheOthers()
    {
        // Given
        var zone = CreateZone();
        var blueprintVersion = zone.DraftNewVersion("1.0.0", GitSource(), null, null, null);
        var reader = Reader(zone.Id, "region_code");

        var environment = EnvironmentBuiltFrom(
            blueprintVersion,
            slots:
            [
                new SlotDefinition("eu", null, [new EnvironmentOutput("region_code", "\"eu\"")]),
                new SlotDefinition("us", null)
            ]);

        // When / Then
        Assert.IsEmpty(Problems(reader, environment, zone, blueprintVersion, "eu"));
        Assert.HasCount(1, Problems(reader, environment, zone, blueprintVersion, "eu", "us"));
    }

    // Why: a chart placed where no slot reaches a cluster would publish and fail at every rollout there; said where
    // the placement is written, in the words a run would refuse it with.
    [TestMethod]
    public void AKeyTheLevelNeeds_ThatASlotDoesNotAnswer_IsRefusedWithTheKey()
    {
        // Given
        var reader = Reader(null);
        var environment = new EnvironmentVersion(
            Guid.CreateVersion7(), "1.0.0", EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()), Hosting.On(ATarget), null, false, null, null, null, null, null);

        // When
        var problem = Problems(reader, environment, null, null).Single();

        // Then
        Assert.Contains("installs its chart into kubernetes", problem);
        Assert.Contains("reach nothing as it", problem);
    }
}
