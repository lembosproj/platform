using Lembos.Orchestrator.GraphQL.Client;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared.Workflows;

/// <summary>
/// The one next step for a run that ended short, or for a placement (ADR012). The server decides it by the rules its
/// command refuses by, so a button here is one the command accepts; the page only renders.
/// </summary>
public partial class NextStepPanel
{
    [Parameter, EditorRequired] public INextStepAdviceFields Step { get; set; } = null!;

    /// <summary>Names the group that found a resource, where the work has several; null names none.</summary>
    [Parameter] public Func<string, string?>? GroupLabel { get; set; }

    /// <summary>True while an action runs, so a second click does not start a second one.</summary>
    [Parameter] public bool Busy { get; set; }

    [Parameter] public EventCallback OnRetry { get; set; }

    [Parameter] public EventCallback<string> OnAdopt { get; set; }

    [Parameter] public EventCallback<string> OnReplace { get; set; }

    /// <summary>Redeploys the version in force, and adopts the addresses it is given.</summary>
    [Parameter] public EventCallback<IReadOnlyList<string>> OnRedeploy { get; set; }

    private IEnumerable<INextStepFields> Resources => Step.Resources.Cast<INextStepFields>();

    private IReadOnlyList<string> Addresses => [.. Resources.Select(resource => resource.Address)];

    /// <summary>Whether it redeploys the version, rather than opening the next attempt of earlier work.</summary>
    private bool Redeploys => Step.InstanceId is not null;

    /// <summary>Whether the step has buttons of its own. An adoption by a retry has them on each resource.</summary>
    private bool HasOwnActions => Step.Action switch
    {
        NextStepAction.None => false,
        NextStepAction.Adopt => Redeploys,
        _ => true
    };

    /// <summary>The step in a few words, which the chip that opens this shows too.</summary>
    public static string HeadingOf(INextStepAdviceFields step) => step.Action switch
    {
        NextStepAction.Redeploy => "Next step: redeploy",
        NextStepAction.Retry => "Next step: retry",
        NextStepAction.Adopt => "Next step: adopt",
        _ => "No next step"
    };

    private string Explanation(INextStepFields resource) => resource.Choice switch
    {
        AdoptionChoice.Adopt when Redeploys =>
            "The latest deployment left it here, so it is this instance's own. Adopt it if it still exists: the run brings "
            + "it under the state as it is. If it was deleted, redeploy without adopting, which makes it again.",
        AdoptionChoice.Adopt =>
            "A try of this work was making it when it was interrupted, so it is this instance's own. Adopt it: the retry "
            + "brings it under the state as it stands, and its plan shows the import for approval.",
        AdoptionChoice.RetryOrReplace =>
            "An earlier create of it failed, so the cloud may still remove it. Retry first, which changes nothing there. "
            + "If it still stands, replace it: the retry brings it under the state, then destroys it and makes it again, "
            + "which its plan shows for approval.",
        _ => resource.Reason ?? "Lembos did not make it, so it is neither adopted nor replaced."
    };
}
