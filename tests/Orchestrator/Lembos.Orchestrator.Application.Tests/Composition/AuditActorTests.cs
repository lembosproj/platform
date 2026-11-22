using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Application.Tests.Composition;

/// <summary>Who an audit entry names: the principal that made the call (ADR003).</summary>
[TestClass]
public class AuditActorTests
{
    private OrchestratorServices _services = null!;

    [TestInitialize]
    public void Setup() => _services = new OrchestratorServices();

    [TestCleanup]
    public void Cleanup() => _services.Dispose();

    // Why: work is stamped with whoever asked for it. Named from that stamp, an entry said the requester failed the
    // step the Execution Agent reported — the trail naming somebody for work they did not do. An entry names the
    // principal that made the call.
    [TestMethod]
    public async Task AnEntry_NamesThePrincipalThatMadeTheCall_NotTheRequester()
    {
        // Given — a plan Ada asked for, on its last step, and another principal reporting on it.
        var scenario = await DeliveryScenario.SeedAsync(_services.Database);
        var (provision, execution) = scenario.NewSlotPreview();
        foreach (var passed in new[] { InstanceWorkflow.Keys.Resolve, InstanceWorkflow.Keys.Init, InstanceWorkflow.Keys.Plan })
            execution.SkipStep(passed, "Not needed here.", scenario.ActorId);

        execution.StartStep(InstanceWorkflow.Keys.Policy, scenario.ActorId);
        _services.Context.Workflows.Add(provision);
        _services.Context.GroupExecutions.Add(execution);
        var (agent, _) = TestData.SeedPrincipals(_services.Context, "-agent");
        await _services.Context.SaveChangesAsync();

        _services.Principal.As(agent.Id).WithPermissions(Permission.Internal.Execution.Workflows);

        // When
        await _services.SendAsync<FailWorkflowStepCommand, Guid>(
            new FailWorkflowStepCommand(execution.Id, InstanceWorkflow.Keys.Policy, "The policy could not be decided"));

        // Then
        await using var reading = _services.Database.NewContext();
        var failed = await reading.AuditLog.AsNoTracking()
            .SingleAsync(entry => entry.EntityId == execution.Id && entry.EventName == "group-execution-failed");
        var created = await reading.AuditLog.AsNoTracking()
            .SingleAsync(entry => entry.EntityId == provision.Id && entry.EventName == "workflow-created");

        Assert.AreEqual(agent.Id, failed.ActorId, "The entry names the requester, not the principal that called.");

        // Committed outside the pipeline, as seeding is: the workflow's own audit fields still say who.
        Assert.AreEqual(scenario.ActorId, created.ActorId);
    }
}
