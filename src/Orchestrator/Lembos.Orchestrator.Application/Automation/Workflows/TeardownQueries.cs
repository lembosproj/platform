using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;

namespace Lembos.Orchestrator.Application.Automation.Workflows;

/// <summary>
/// Why a component's or a resource's placement may not be torn down now, worded for its reader. Null where it may.
/// </summary>
/// <remarks>
/// It makes the same check as the teardown request (<see cref="TeardownRequestCheck"/>). So the instance page offers
/// Tear down only where it would be accepted, and says why not where it would be refused. A page that always offered it
/// would learn of a refusal only after the reason was typed and sent. A placement the reader does not reach is refused
/// for that reason, as the request is. Decommission policy is not asked: it is judged as the teardown is made.
/// </remarks>
[RequiresPermission(PermissionNames.AutomationWorkflowsRead)]
public sealed record GetWorkloadInstanceTeardownRefusalQuery(Guid InstanceId)
    : IQuery<GetWorkloadInstanceTeardownRefusalQuery, string?>;

internal sealed class GetWorkloadInstanceTeardownRefusalQueryHandler(
    IWorkloadInstanceReader instances,
    TeardownRequestCheck check) : IRequestHandler<GetWorkloadInstanceTeardownRefusalQuery, ValueTask<string?>>
{
    public async ValueTask<string?> Handle(GetWorkloadInstanceTeardownRefusalQuery request, CancellationToken cancellationToken)
    {
        if (await instances.GetAsync(request.InstanceId, cancellationToken) is not { } instance)
            return null;

        try
        {
            var name = await check.NameOfReachableAsync(instance, cancellationToken);
            return (await check.CheckAsync(instance, name, cancellationToken)).Refusal;
        }
        catch (Exception refused) when (refused is ForbiddenException or NotFoundException)
        {
            return refused.Message;
        }
    }
}
