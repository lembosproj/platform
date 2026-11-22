using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Application.Infrastructure.Blueprints;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Infrastructure.Repositories.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Application.Tests.Infrastructure;

/// <summary>
/// A blueprint's limits through the draft's commands and back out of the database, and a value held to them (ADR014).
/// </summary>
[TestClass]
public class InputLimitHandlerTests
{
    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    private static readonly InputBindingInput BySpec = new(string.Empty, "Spec");

    private async Task<(Guid ActorId, Blueprint Blueprint, BlueprintVersion Draft)> SeedAsync()
    {
        var context = _database.Context;
        var (actor, owner) = TestData.SeedPrincipals(context);

        var blueprint = TestData.WorkloadBlueprint(owner.Id, actor.Id, "rds", BlueprintType.Resource, BlueprintToolType.Terraform);
        var draft = blueprint.DraftNewVersion("1.0.0", TestData.Source(), null, null, actor.Id);

        context.Blueprints.Add(blueprint);
        await context.SaveChangesAsync();

        return (actor.Id, blueprint, draft);
    }

    private async Task SendAsync(Guid actorId, AddInputDefinitionCommand command)
    {
        await using var writing = _database.NewContext();
        await new AddInputDefinitionCommandHandler(new BlueprintRepository(writing), new TestPrincipal(actorId), new TestOwnershipGuard())
            .Handle(command, CancellationToken.None);
        await writing.SaveChangesAsync();
    }

    private async Task SendAsync(Guid actorId, UpdateInputDefinitionCommand command)
    {
        await using var writing = _database.NewContext();
        await new UpdateInputDefinitionCommandHandler(new BlueprintRepository(writing), new TestPrincipal(actorId), new TestOwnershipGuard())
            .Handle(command, CancellationToken.None);
        await writing.SaveChangesAsync();
    }

    private async Task<InputDefinition> StoredAsync(Guid blueprintId, Guid draftId, string name)
    {
        await using var reading = _database.NewContext();
        var blueprint = await reading.Blueprints.Include(each => each.Versions).SingleAsync(each => each.Id == blueprintId);
        return blueprint.FindVersion(draftId)!.FindInput(level: null, name)!;
    }

    // Why: a limit is the platform's decision about a module it does not own. Lost on the way to the database, or
    // dropped by a save that did not touch it — an answer written in the row — it would stop holding values with
    // nothing said.
    [TestMethod]
    public async Task ALimit_IsStored_KeptByASaveThatLeavesItOut_AndHoldsAValue()
    {
        // Given
        var (actorId, blueprint, draft) = await SeedAsync();
        await SendAsync(actorId, new AddInputDefinitionCommand(
            blueprint.Id, draft.Id, Level: null, "replicas", """{"type":"integer","minimum":0}""", Bindings: [BySpec],
            Limits: [new InputLimitInput(string.Empty, "Maximum", "20")]));

        // When
        await SendAsync(actorId, new UpdateInputDefinitionCommand(
            blueprint.Id, draft.Id, Level: null, "replicas", "replicas", """{"type":"integer","minimum":0}""",
            Description: "How many run.", Bindings: [BySpec]));
        var stored = await StoredAsync(blueprint.Id, draft.Id, "replicas");

        // Then
        Assert.AreEqual("How many run.", stored.Description);
        Assert.AreEqual(new InputLimit(string.Empty, LimitKeyword.Maximum, "20"), stored.Limits.Single());
        Assert.IsNull(InputTypeCheck.Explain(stored, "replicas", "20"));
        Assert.IsNotNull(InputTypeCheck.Explain(stored, "replicas", "21"));
    }

    // Why: an allowed value the type itself refuses is a choice a spec author would be offered and then refused for.
    [TestMethod]
    public async Task AnAllowedValueTheTypeRefuses_IsRefused()
    {
        // Given
        var (actorId, blueprint, draft) = await SeedAsync();

        // When
        var refusal = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() => SendAsync(actorId, new AddInputDefinitionCommand(
            blueprint.Id, draft.Id, Level: null, "port", """{"type":"integer"}""", Bindings: [BySpec],
            Limits: [new InputLimitInput(string.Empty, "Enum", """[80,"http"]""")])));

        // Then
        Assert.Contains("allows \"http\"", refusal.Message);
    }
}
