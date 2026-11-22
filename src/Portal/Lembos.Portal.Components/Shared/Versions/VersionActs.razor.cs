using Lembos.Orchestrator.GraphQL.Client;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared.Versions;

public partial class VersionActs : ComponentBase
{
    [Parameter, EditorRequired] public VersionStatus Status { get; set; }

    /// <summary>The permission that drafting and publishing require.</summary>
    [Parameter, EditorRequired] public string WritePermission { get; set; } = string.Empty;

    /// <summary>The permission that deprecating and withdrawing require.</summary>
    [Parameter] public string ArchivePermission { get; set; } = string.Empty;

    /// <summary>
    /// The permission that discarding a draft requires, where it is not <see cref="WritePermission"/>.
    /// </summary>
    [Parameter] public string? DiscardPermission { get; set; }

    /// <summary>Why a draft cannot be published yet (<see cref="Readiness.Blocker"/>), or null when it can.</summary>
    [Parameter] public string? PublishBlocker { get; set; }

    [Parameter] public EventCallback OnRename { get; set; }

    [Parameter] public EventCallback OnDiscard { get; set; }

    [Parameter] public EventCallback OnPublish { get; set; }

    /// <summary>Offered on a published version only where the aggregate deprecates one.</summary>
    [Parameter] public EventCallback OnDeprecate { get; set; }

    /// <summary>Offered on a published version only where the aggregate withdraws one.</summary>
    [Parameter] public EventCallback OnWithdraw { get; set; }

    /// <summary>Offered on a withdrawn version only where the aggregate brings one back.</summary>
    [Parameter] public EventCallback OnReactivate { get; set; }
}
