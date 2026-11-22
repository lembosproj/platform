using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Delivery.Environments;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Repositories.Automation;
using Lembos.Orchestrator.Infrastructure.Repositories.Delivery;
using Lembos.Orchestrator.Infrastructure.Repositories.Infrastructure;

namespace Lembos.Orchestrator.Application.Tests.Delivery;

/// <summary>
/// An environment version started from the one in force and edited section by section — through the handlers and
/// the database (ADR017).
/// </summary>
[TestClass]
public class EnvironmentDraftHandlerTests
{
    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    private async Task<Guid> SendAsync<TCommand>(
        DeliveryScenario scenario,
        TCommand command,
        Func<EnvironmentRepository, TestPrincipal, TestOwnershipGuard, Func<TCommand, CancellationToken, ValueTask<Guid>>> handler)
    {
        await using var writing = _database.NewContext();
        var id = await handler(new EnvironmentRepository(writing), new TestPrincipal(scenario.ActorId), new TestOwnershipGuard())(
            command, CancellationToken.None);

        await writing.SaveChangesAsync();
        return id;
    }

    // Why: a section edit is one load, one change and one save of a JSON-columned version; a mapping or copy
    // mistake — a value still owned by the version it came from, a slot lost on save — hides from domain tests.
    [TestMethod]
    public async Task ADraftStartedFromTheVersionInForce_KeepsEachSectionSaved()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database, slotName: "us");
        var inForce = scenario.Environment.EffectiveVersion!;

        // When
        var draftId = await SendAsync(scenario,
            new StartEnvironmentDraftCommand(
                scenario.Environment.Id, "2.0.0", inForce.BlueprintVersionRef.Id, scenario.ExecutionTarget.Id, inForce.Id),
            (environments, principal, ownership) => new StartEnvironmentDraftCommandHandler(environments, new ExecutionTargetRepository(_database.Context), principal, ownership).Handle);

        await SendAsync(scenario,
            new SetEnvironmentDraftSlotCommand(scenario.Environment.Id, draftId, new SlotDefinitionInput(
                "eu", [new SlotDimensionDto("region", "eu-west-1")])),
            (environments, principal, ownership) => new SetEnvironmentDraftSlotCommandHandler(environments, new WorkflowRepository(_database.Context), new ExecutionTargetRepository(_database.Context), principal, ownership).Handle);

        await SendAsync(scenario,
            new SetEnvironmentDraftOutputCommand(scenario.Environment.Id, draftId, new EnvironmentOutputDto("tier", "\"small\"")),
            (environments, principal, ownership) => new SetEnvironmentDraftOutputCommandHandler(environments, new WorkflowRepository(_database.Context), principal, ownership).Handle);

        await SendAsync(scenario,
            new SetEnvironmentDraftNotesCommand(scenario.Environment.Id, draftId, "A second slot."),
            (environments, principal, ownership) => new SetEnvironmentDraftNotesCommandHandler(environments, new WorkflowRepository(_database.Context), principal, ownership).Handle);

        // Then
        await using var reading = _database.NewContext();
        var draft = (await new EnvironmentRepository(reading).GetAsync(scenario.Environment.Id))!.FindVersion(draftId)!;

        Assert.AreEqual("2.0.0", draft.VersionTag);
        Assert.AreEqual("A second slot.", draft.Description);
        Assert.AreSequenceEqual(
            inForce.Slots.Select(slot => slot.Name).Append("eu").ToList(), [.. draft.Slots.Select(slot => slot.Name)], SequenceOrder.InAnyOrder);
        Assert.AreEqual("\"small\"", draft.FindOutput("tier")!.Json);
        Assert.AreEqual(inForce.BlueprintVersionRef, draft.BlueprintVersionRef);
    }

    // Why: a slot is stored as JSON, and an override's sensitivity was dropped on the way in — a sensitive value saved
    // by one slot read back as plain text, shown on every page that reads the slot.
    [TestMethod]
    public async Task ASlotsSensitiveOverride_StaysSensitiveOnceSaved()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database, slotName: "us");
        var draftId = await SendAsync(scenario,
            new StartEnvironmentDraftCommand(
                scenario.Environment.Id, "2.0.0", scenario.Environment.EffectiveVersion!.BlueprintVersionRef.Id, scenario.ExecutionTarget.Id, null),
            (environments, principal, ownership) => new StartEnvironmentDraftCommandHandler(environments, new ExecutionTargetRepository(_database.Context), principal, ownership).Handle);

        // When
        await SendAsync(scenario,
            new SetEnvironmentDraftSlotCommand(scenario.Environment.Id, draftId, new SlotDefinitionInput(
                "eu", [new SlotDimensionDto("region", "eu-west-1")],
                OutputOverrides: [new EnvironmentOutputDto("payment_key", "\"vault:eu/payments\"", Sensitive: true)])),
            (environments, principal, ownership) => new SetEnvironmentDraftSlotCommandHandler(environments, new WorkflowRepository(_database.Context), new ExecutionTargetRepository(_database.Context), principal, ownership).Handle);

        // Then
        await using var reading = _database.NewContext();
        var draft = (await new EnvironmentRepository(reading).GetAsync(scenario.Environment.Id))!.FindVersion(draftId)!;

        Assert.IsTrue(draft.FindOutput("payment_key", "eu")!.Sensitive);
    }

    // Why: a version id that names nothing is a caller referring to something that is not there — a different
    // answer from a refusal.
    [TestMethod]
    public async Task ASectionOfAVersionThatIsNotThere_IsNotFound()
    {
        var scenario = await DeliveryScenario.SeedAsync(_database);

        await Assert.ThrowsExactlyAsync<Exceptions.NotFoundException>(() => SendAsync(scenario,
            new SetEnvironmentDraftNotesCommand(scenario.Environment.Id, Guid.CreateVersion7(), "Noted."),
            (environments, principal, ownership) => new SetEnvironmentDraftNotesCommandHandler(environments, new WorkflowRepository(_database.Context), principal, ownership).Handle));
    }

    // Why: the version page shows what each input comes to, and only if it is the run's own resolution — the
    // environment's identity, the values the version supplies — is it worth reading beside what the author wrote.
    [TestMethod]
    public async Task WhatALevelComesTo_IsResolvedAsARunWouldResolveIt()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database, slotName: "us");
        var zone = TestData.Blueprint(scenario.Owner.Id, scenario.ActorId, "landing-zone", BlueprintType.Environment,
            BlueprintToolType.Terraform);
        var blueprintVersion = zone.PublishNewVersion(
            "1.0.0", TestData.Source(), null,
            [
                Declare.Reads("name", "environment.qualifiedName"),
                Declare.SuppliedBy(InputProvider.Environment, "cidr")
            ],
            null, null, null, scenario.ActorId);
        _database.Context.Blueprints.Add(zone);

        var draft = scenario.Environment.StartDraftVersion(
            "2.0.0", EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, blueprintVersion.Id),
            Hosting.Entry(scenario.ExecutionTarget.ToRef()), null, null, scenario.ActorId);
        scenario.Environment.SetDraftInputValue(draft.Id, InputValue.Literal("cidr", "\"10.0.0.0/16\""), scenario.ActorId);
        await _database.Context.SaveChangesAsync();

        // When
        await using var reading = _database.NewContext();
        var resolution = await new GetEnvironmentVersionResolutionQueryHandler(
                new EnvironmentRepository(reading), new EnvironmentInstanceRepository(reading),
                new ExecutionTargetRepository(reading), new BlueprintRepository(reading))
            .Handle(new GetEnvironmentVersionResolutionQuery(scenario.Environment.Id, draft.Id), CancellationToken.None);
        var values = resolution!.Foundation;

        // Then
        var inputs = System.Text.Json.Nodes.JsonNode.Parse(values.InputsJson)!;
        Assert.AreEqual(scenario.Environment.Name.ToString(), inputs["name"]!.GetValue<string>());
        Assert.AreEqual("10.0.0.0/16", inputs["cidr"]!.GetValue<string>());
        Assert.IsEmpty(values.Unresolved);
    }

    // Why: the foundation is resolved from one slot, and a slot publishing its own value for a declared output
    // showed that slot's as the environment's; the foundation says the version's, the slot carries its own.
    [TestMethod]
    public async Task ASlotsOwnValueForADeclaredOutput_IsTheSlots_AndTheFoundationKeepsTheVersions()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database, slotName: "us");
        var zone = TestData.Blueprint(scenario.Owner.Id, scenario.ActorId, "landing-zone", BlueprintType.Environment,
            BlueprintToolType.Terraform);
        var blueprintVersion = zone.PublishNewVersion(
            "1.0.0", TestData.Source(), null, null, [new OutputDeclaration("tier", Source: new DeclaredOutput(sensitive: false))],
            null, null, scenario.ActorId);
        _database.Context.Blueprints.Add(zone);

        var draft = scenario.Environment.StartDraftVersion(
            "2.0.0", EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, blueprintVersion.Id),
            Hosting.Entry(scenario.ExecutionTarget.ToRef()), null, null, scenario.ActorId);
        scenario.Environment.SetDraftOutput(draft.Id, new EnvironmentOutput("tier", "\"small\""), scenario.ActorId);
        scenario.Environment.SetDraftSlot(draft.Id, draft.Slots[0].Name, new SlotDefinition(
            draft.Slots[0].Name, null, [new EnvironmentOutput("tier", "\"large\"")]), scenario.ActorId);
        await _database.Context.SaveChangesAsync();

        // When
        await using var reading = _database.NewContext();
        var resolution = (await new GetEnvironmentVersionResolutionQueryHandler(
                new EnvironmentRepository(reading), new EnvironmentInstanceRepository(reading),
                new ExecutionTargetRepository(reading), new BlueprintRepository(reading))
            .Handle(new GetEnvironmentVersionResolutionQuery(scenario.Environment.Id, draft.Id), CancellationToken.None))!;

        // Then
        Assert.AreEqual("\"small\"", resolution.Foundation.Outputs.Single(output => output.Name == "tier").Json);
        Assert.AreEqual("\"large\"", resolution.Slots.Single().Outputs.Single(output => output.Name == "tier").Json);
    }
}
