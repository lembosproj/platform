using Lembos.Core.Authorization;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared;

public partial class PermissionsTable : ComponentBase
{
    [Parameter, EditorRequired] public string Title { get; set; } = string.Empty;

    /// <summary>The permissions as the server names them: <c>{area}:{about}:{allows}</c>.</summary>
    [Parameter, EditorRequired] public IReadOnlyList<string> Permissions { get; set; } = [];

    [Parameter] public RenderFragment? Actions { get; set; }

    /// <summary>What a reader needs to know before the rows, such as a limit on the whole set.</summary>
    [Parameter] public RenderFragment? Before { get; set; }

    [Parameter] public bool Busy { get; set; }

    [Parameter] public string? Error { get; set; }

    [Parameter] public EventCallback OnRetry { get; set; }

    [Parameter] public string EmptyTitle { get; set; } = "Grants nothing";

    [Parameter] public string? EmptyDescription { get; set; }

    private string? _search;

    private void SearchFor(string? text) => _search = string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    internal IReadOnlyList<PermissionRow> Rows =>
    [
        .. Permissions
            .Where(value => _search is not { } text || value.Contains(text, StringComparison.OrdinalIgnoreCase))
            .Select(PermissionRow.Of)
            .OrderBy(row => row.Area, StringComparer.OrdinalIgnoreCase)
            .ThenBy(row => row.About, StringComparer.OrdinalIgnoreCase)
            .ThenBy(row => row.Allows, StringComparer.OrdinalIgnoreCase)
    ];

    /// <summary>One permission, split into the parts its name is made of.</summary>
    /// <param name="MachineOnly">Held only by a service account (<see cref="Permission.IsInternalValue"/>).</param>
    internal sealed record PermissionRow(string Value, string Area, string About, string Allows, bool MachineOnly)
    {
        /// <remarks>A value that is not three parts is shown whole as its area, so no permission is hidden.</remarks>
        public static PermissionRow Of(string value) => value.Split(':') is [var area, var about, var allows]
            ? new(value, area, about, allows, Permission.IsInternalValue(value))
            : new(value, value, string.Empty, string.Empty, Permission.IsInternalValue(value));
    }
}
