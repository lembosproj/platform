using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Infrastructure.Blueprints;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.SourceInterfaces;
using Lembos.Orchestrator.Infrastructure.Repositories.Infrastructure;

namespace Lembos.Orchestrator.Application.Tests.Infrastructure;

/// <summary>
/// How a draft level's inputs and outputs stand to what its module was last read to declare: the comparison the
/// version's tables show on each row, and that decides what a row's sheet leaves to the module (ADR018).
/// </summary>
[TestClass]
public class ToolComparisonTests
{
    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    private async Task<(Blueprint Blueprint, BlueprintVersion Draft)> SeedAsync()
    {
        var context = _database.Context;
        var (actor, owner) = TestData.SeedPrincipals(context);

        var blueprint = TestData.WorkloadBlueprint(owner.Id, actor.Id, "rds", BlueprintType.Resource, BlueprintToolType.Terraform);
        var draft = blueprint.DraftNewVersion("1.0.0", TestData.Source(), null, null, actor.Id);
        blueprint.AddDraftInput(draft.Id, null, Declare.SuppliedBy(InputProvider.Spec, "region", """{"type":"string"}"""), actor.Id);
        blueprint.AddDraftInput(draft.Id, null, Declare.SuppliedBy(InputProvider.Spec, "size", """{"type":"string"}"""), actor.Id);
        blueprint.AddDraftInput(draft.Id, null, Declare.SuppliedBy(InputProvider.Spec, "legacy"), actor.Id);
        blueprint.AddDraftOutput(draft.Id, null, new OutputDeclaration("endpoint", Source: new OwnOutput(false)), actor.Id);
        blueprint.AddDraftOutput(draft.Id, null, new OutputDeclaration("old", Source: new OwnOutput(false)), actor.Id);

        context.Blueprints.Add(blueprint);
        await context.SaveChangesAsync();

        return (blueprint, draft);
    }

    private async Task<Guid> ReadAsync(Blueprint blueprint, BlueprintVersion draft, BlueprintArtifactSource readFrom)
    {
        var observed = SourceInterface.Observe(blueprint.Id, draft.Id, level: null, null);
        observed.Begin(readFrom, "sha256:a", publishesOutputs: true, null);
        observed.Append(
            "sha256:a",
            [
                new ObservedInput("region", 0, """{"type":"string"}""", required: false, null, null),
                new ObservedInput("size", 1, """{"type":"integer"}""", required: false, null, null),
                new ObservedInput("zone", 2, """{"type":"string"}""", required: true, null, null)
            ],
            [
                new ObservedOutput("endpoint", 0, null, null, sensitive: false),
                new ObservedOutput("port", 1, null, null, sensitive: false)
            ],
            null);
        observed.Finish("sha256:a", expectedInputs: 3, expectedOutputs: 2, null);

        await using var writing = _database.NewContext();
        writing.SourceInterfaces.Add(observed);
        await writing.SaveChangesAsync();

        return observed.Id;
    }

    private async Task<ToolComparisonModel> CompareAsync(Guid readingId)
    {
        await using var reading = _database.NewContext();

        return await new GetToolComparisonQueryHandler(new SourceInterfaceRepository(reading), new BlueprintRepository(reading))
            .Handle(new GetToolComparisonQuery(readingId), CancellationToken.None);
    }

    // Why: a version that drifted from its module — a type changed by hand, a variable the module no longer has, one it
    // added — showed nothing until the next import changed it, and its sheet let the author edit what the import would
    // take back.
    [TestMethod]
    public async Task EachRow_IsTheSame_Differs_IsNotInTheModule_OrIsNotTaken()
    {
        // Given
        var (blueprint, draft) = await SeedAsync();
        var reading = await ReadAsync(blueprint, draft, draft.Tool.Source!);

        // When
        var compared = await CompareAsync(reading);

        // Then
        Assert.IsTrue(compared.OfSource);
        Assert.AreSequenceEqual(
            [("region", "Same"), ("size", "Differs"), ("zone", "NotTaken"), ("legacy", "NotInTool")],
            compared.Inputs.Select(row => (row.Name, row.Comparison)).ToList());
        Assert.AreSequenceEqual(["type"], compared.Inputs.Single(row => row.Name == "size").Aspects.ToList());
        Assert.AreEqual("""{"type":"integer"}""", compared.Inputs.Single(row => row.Name == "size").Declared?.TypeSchema);
        Assert.IsNull(compared.Inputs.Single(row => row.Name == "legacy").Declared);
        Assert.AreSequenceEqual(
            [("endpoint", "Same"), ("port", "NotTaken"), ("old", "NotInTool")],
            compared.Outputs.Select(row => (row.Name, row.Comparison)).ToList());
    }

    // Why: a reading of the source the level named before says nothing of the one it names now; compared anyway, the
    // sheet would leave fields to a module the level no longer uses.
    [TestMethod]
    public async Task AReadingOfAnotherSource_ComparesNothing()
    {
        // Given
        var (blueprint, draft) = await SeedAsync();
        var reading = await ReadAsync(blueprint, draft,
            new OciSource("ghcr.io/lembos/charts", "web-service", "1.0.0"));

        // When
        var compared = await CompareAsync(reading);

        // Then
        Assert.IsFalse(compared.OfSource);
        Assert.IsEmpty(compared.Inputs);
        Assert.IsEmpty(compared.Outputs);
    }
}
