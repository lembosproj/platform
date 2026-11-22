using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Application.Tests.Governance;

/// <summary>A group execution's progress in the audit trail: what it writes, and what it does not (ADR003).</summary>
[TestClass]
public class AuditProgressTests
{
    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    // Why: a workflow's trail is what was asked, decided and how it ended. Its steps starting and finishing are the
    // machine reporting in — on the group execution already — and written to the trail they buried the rest. They must
    // still reach the pages that follow the group, which re-read on them, so the commit announces it all the same.
    [TestMethod]
    public async Task AGroupsProgress_WritesNoEntry_AndIsStillAnnounced()
    {
        // Given — a plan asked for, and its group on its first step, in one commit.
        var scenario = await DeliveryScenario.SeedAsync(_database);
        var (provision, execution) = scenario.NewSlotPreview();
        execution.StartStep(InstanceWorkflow.Keys.Resolve, scenario.ActorId);
        _database.Context.Workflows.Add(provision);
        _database.Context.GroupExecutions.Add(execution);
        ((IEntityActivitySource)_database.Context).DrainActivity();

        // When
        await _database.Context.SaveChangesAsync();

        // Then
        var written = await _database.Context.AuditLog.AsNoTracking()
            .Where(entry => entry.EntityId == provision.Id || entry.EntityId == execution.Id)
            .Select(entry => entry.EventName)
            .ToListAsync();

        Assert.Contains("workflow-created", written);
        Assert.DoesNotContain("step-execution-changed", written);
        Assert.Contains(
            execution.Id,
            ((IEntityActivitySource)_database.Context).DrainActivity().Select(activity => activity.Id).ToList());
    }
}
