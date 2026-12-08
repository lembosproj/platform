using GreenDonut.Data;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Lembos.Orchestrator.Infrastructure.Repositories.Automation;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.ReadStores.Automation;

internal sealed class WorkflowReadStore(OrchestratorDbContext context) : IWorkflowReadStore
{
    public async Task<Page<Workflow>> PageAsync(
        WorkflowFilter filter,
        PagingArguments paging,
        CancellationToken ct = default)
    {
        // The page's rows first, then each whole: paging a query that brings its groups and attempts would page their
        // rows. The same reason as the repository's offset page.
        var page = await WorkflowRepository.Matching(context, filter)
            .AsNoTracking()
            .OrderByDescending(workflow => workflow.CreatedAt)
            .ThenByDescending(workflow => workflow.Id)
            .ReadPageAsync(paging, ct);

        var ids = page.Items.Select(workflow => workflow.Id).ToList();
        var whole = await WorkflowRepository.Whole(context)
            .AsNoTracking()
            .Where(workflow => ids.Contains(workflow.Id))
            .ToDictionaryAsync(workflow => workflow.Id, ct);

        return page.MapItems(paging, workflow => whole.GetValueOrDefault(workflow.Id));
    }
}
