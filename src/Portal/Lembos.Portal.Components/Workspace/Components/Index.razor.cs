using Lembos.Core.Authorization;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;
using Lembos.Portal.Components.Workspace.Components.Dialogs;
using Microsoft.AspNetCore.Components;
using MudBlazor;
using StrawberryShake;

namespace Lembos.Portal.Components.Workspace.Components;

public partial class Index : EntityListPageBase<IListComponents_ComponentsConnection_Nodes>
{
    /// <summary>
    /// Short because it is user-visible. <c>?q=api&amp;lifecycle=beta</c> is something a person can read,
    /// edit and send to a colleague.
    /// </summary>
    private const string LifecycleFacet = "lifecycle";
    private const string StatusFacet = "status";

    /// <summary>
    /// The closed set, spelled the way the domain spells it.
    /// </summary>
    /// <remarks>
    /// Hard-coded rather than fetched, because <c>LifecycleStage</c> is closed by design. Governance policies match
    /// on it, so a free-form value would leave a guardrail that looks configured but enforces nothing. A dropdown that
    /// offered any other value would offer a filter that matches no rows.
    /// </remarks>
    private static readonly string[] Lifecycles =
        ["experimental", "beta", "production", "deprecated", "retired"];

    [Inject] private IOrchestratorClient Orchestrator { get; set; } = null!;

    protected override EntityType Type => EntityTypes.Components;

    protected override IReadOnlyList<string> Facets => [MineFacet, LifecycleFacet, StatusFacet, SystemFacet];
    /// <summary>The system id, in the URL — so "everything in order-management" is an address.</summary>
    private const string SystemFacet = "system";

    /// <summary>
    /// The system as the picker knows it, which the URL cannot carry.
    /// </summary>
    /// <remarks>
    /// Resolved when the page opens with the parameter already set, so a shared link shows the system's name rather
    /// than a blank control above a filtered list. A blank control there looks like a list that narrowed itself.
    /// </remarks>
    private SoftwareSystemOption? _systemFilter;

    private void OnSystemFilterChanged(SoftwareSystemOption? system)
    {
        _systemFilter = system;
        SetFacet(SystemFacet, system?.Id.ToString());
    }

    protected override async Task OnQueryParamsChangedAsync(QueryParamState query)
    {
        await base.OnQueryParamsChangedAsync(query);

        if (Facet(SystemFacet) is null)
        {
            _systemFilter = null;
            return;
        }

        if (_systemFilter is not null && _systemFilter.Id.ToString() == Facet(SystemFacet))
            return;

        if (FacetId(SystemFacet) is { } systemId)
        {
            var result = await Orchestrator.GetSoftwareSystem.ExecuteAsync(systemId, ComponentCancellationToken);

            if (!result.IsErrorResult() && result.Data?.SoftwareSystem is { } system)
                _systemFilter = new SoftwareSystemOption(system.Id, system.QualifiedName,
                    system.Metadata?.Description);
        }
    }


    protected override string EmptyDescription =>
        IsFiltered
            ? "Nothing matches the current filters. Clear them to see the whole catalogue."
            : "A component is declared in the catalogue before it can be deployed anywhere.";

    private const string CreateDialog = "new";

    protected override IReadOnlyDictionary<string, DialogRoute> DialogRoutes =>
        new Dictionary<string, DialogRoute> { [CreateDialog] = new(PermissionNames.CatalogComponentsWrite, Create) };

    /// <summary>
    /// Opens the create dialog, pre-filled with the system currently being filtered on.
    /// </summary>
    /// <remarks>
    /// Pre-filled because people most often reach this after they narrowed the list to a system and noticed that
    /// something is missing from it. The page fills in the system they are already looking at, so they do not have to
    /// type it again.
    /// </remarks>
    private async Task Create()
    {
        var dialog = await Dialogs.ShowAsync<CreateComponent>(
            "New component",
            new DialogParameters<CreateComponent> { { form => form.System, _systemFilter } },
            new DialogOptions { MaxWidth = MaxWidth.Small, FullWidth = true, CloseButton = true });

        if (await dialog.Result is { Canceled: false })
            await Load();
    }

    protected override async Task<(string?, PagedItems<IListComponents_ComponentsConnection_Nodes>?)> FetchAsync(
        CancellationToken cancellation)
    {
        var result = await Orchestrator.ListComponents.ExecuteAsync(
            Search, Facet(LifecycleFacet), Facet(StatusFacet), FacetId(SystemFacet),
            blueprintId: null, first: First, after: After, last: Last, before: Before,
            ownerIds: await OwnerFilterAsync(Orchestrator, cancellation), cancellationToken: cancellation);

        var components = result.Data?.ComponentsConnection;

        // The server's message, not a generic one: it is written for a caller and usually says what to do.
        // The Orchestrator's error filter guarantees what arrives here is safe to show.
        return result.IsErrorResult()
            ? (result.Errors[0].Message, null)
            : (null, PagedItems.From(components?.TotalCount ?? 0, components?.Nodes, components?.PageInfo, PageSize));
    }
}
