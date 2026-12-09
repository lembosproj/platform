using DispatchR;
using GreenDonut.Data;
using HotChocolate.Types.Pagination;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Delivery.PlacementRules;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Delivery.PlacementRules;

/// <summary>The placement read fields: which workloads may go where, and in how many slots.</summary>
[QueryType]
public static partial class PlacementRuleQueries
{
    [Operation<GetPlacementRuleQuery>]
    public static async Task<PlacementRuleDto?> GetPlacementRuleAsync(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetPlacementRuleQuery, PlacementRuleDto?>(
            new GetPlacementRuleQuery(id), cancellationToken);

    /// <summary>Every rule matching the filters, highest priority first, then by name.</summary>
    /// <remarks>
    /// This is not precedence: the resolver compares specificity before priority. To know which rule <em>wins</em> for
    /// a workload, ask <c>placementsFor</c>.
    /// </remarks>
    [Operation<ListPlacementRulesQuery>]
    [UseConnection(IncludeTotalCount = true)]
    public static async Task<PageConnection<PlacementRuleDto>> GetPlacementRulesAsync(
        PagingArguments paging,
        IMediator mediator,
        CancellationToken cancellationToken,
        [AcceptedValues(typeof(ListPlacementRulesFilter), nameof(ListPlacementRulesFilter.Status))] string? status = null,
        IReadOnlyList<Guid>? ownerIds = null)
    {
        var page = await mediator.SendAsync<ListPlacementRulesQuery, Page<PlacementRuleDto>>(
            new ListPlacementRulesQuery(new ListPlacementRulesFilter(status, OwnerIds: ownerIds), paging),
            cancellationToken);

        return new PageConnection<PlacementRuleDto>(page);
    }

    /// <summary>Where one workload may be placed, across every active environment, and in how many slots.</summary>
    /// <remarks>
    /// This field answers which rule <em>wins</em>: the single most specific match, not the union. Environments that
    /// no rule admits come back with <c>isAdmitted</c> false rather than being left out, so a reader can see why not.
    /// </remarks>
    [Operation<ResolvePlacementQuery>]
    public static async Task<IReadOnlyList<PlacementDto>> GetPlacementsForAsync(
        string subjectType,
        Guid subjectId,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<ResolvePlacementQuery, IReadOnlyList<PlacementDto>>(
            new ResolvePlacementQuery(subjectType, subjectId), cancellationToken);
}
