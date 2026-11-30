using Lembos.Orchestrator.GraphQL.Client;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared.Workflows;

/// <summary>
/// What to do about each resource a failed run's apply found standing outside its tool's state (ADR012). The server
/// decides each choice by the rule a retry refuses by, so a button here is one the retry accepts; the page only renders.
/// </summary>
public partial class NextStepsPanel
{
    [Parameter, EditorRequired] public IReadOnlyList<INextStepFields> Steps { get; set; } = [];

    /// <summary>Names the group that found a resource, where the work has several; null names none.</summary>
    [Parameter] public Func<string, string?>? GroupLabel { get; set; }

    /// <summary>True while an action runs, so a second click does not start a second retry.</summary>
    [Parameter] public bool Busy { get; set; }

    [Parameter] public EventCallback OnRetry { get; set; }

    [Parameter] public EventCallback<string> OnAdopt { get; set; }

    [Parameter] public EventCallback<string> OnReplace { get; set; }

    private string Heading => Steps.Count == 1 ? "Next step" : "Next steps";

    private static string Explanation(INextStepFields step) => step.Choice switch
    {
        AdoptionChoice.Adopt =>
            "A try of this work was making it when it was interrupted, so it is this instance's own. Adopt it: the retry "
            + "brings it under the state as it stands, and its plan shows the import for approval.",
        AdoptionChoice.RetryOrReplace =>
            "An earlier create of it failed, so the cloud may still remove it. Retry first, which changes nothing there. "
            + "If it still stands, replace it: the retry brings it under the state, then destroys it and makes it again, "
            + "which its plan shows for approval.",
        _ => step.Reason ?? "Lembos did not make it, so it is neither adopted nor replaced."
    };
}
