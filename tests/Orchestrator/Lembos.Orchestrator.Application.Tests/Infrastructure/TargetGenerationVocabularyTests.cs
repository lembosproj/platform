using Lembos.Orchestrator.Application.Infrastructure.Blueprints;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Infrastructure.Repositories.Infrastructure;

namespace Lembos.Orchestrator.Application.Tests.Infrastructure;

/// <summary>The names a version's target generation may read, as a sheet asks for them.</summary>
[TestClass]
public class TargetGenerationVocabularyTests
{
    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    // Why: only an environment blueprint generates targets. Asked of a workload's version, an empty list would read
    // as a version that publishes nothing to read; it is refused saying why.
    [TestMethod]
    public async Task AWorkloadsVersion_IsRefused_SayingOnlyAnEnvironmentsGeneratesTargets()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        await using var reading = _database.NewContext();

        // When
        var refusal = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(async () =>
            await new GetTargetGenerationVocabularyQueryHandler(new BlueprintRepository(reading))
                .Handle(new GetTargetGenerationVocabularyQuery(scenario.BlueprintVersion.Id, "Slot"), CancellationToken.None));

        // Then
        Assert.Contains("Only an environment blueprint's version generates targets", refusal.Message);
    }
}
