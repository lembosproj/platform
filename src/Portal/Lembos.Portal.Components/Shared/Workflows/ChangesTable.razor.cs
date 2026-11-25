using Lembos.Orchestrator.GraphQL.Client;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared.Workflows;

public partial class ChangesTable : ComponentBase
{
    /// <summary>Each resource or object, in the order given.</summary>
    [Parameter, EditorRequired] public IReadOnlyList<ChangeRow> Rows { get; set; } = [];

    /// <summary>How many more changed than <see cref="Rows"/> names.</summary>
    [Parameter] public int Omitted { get; set; }

    /// <summary>
    /// How the table fits in its container. <c>wf-changes-fill</c> makes it reach the container's bottom.
    /// <c>wf-changes-whole</c> draws it whole.
    /// </summary>
    [Parameter] public string? Frame { get; set; }

    /// <summary>
    /// Retries the work, adopting what stands at the address; null where nobody here may. Offered on a row whose tool
    /// found its resource standing outside the state (ADR012).
    /// </summary>
    [Parameter] public Func<string, Task>? Adopt { get; set; }

    /// <summary>One resource or object the table lists: what it is, what was to be done, and how that ended.</summary>
    /// <param name="Outcome">How it ended, when it was changed. Null for a plan or a diff.</param>
    /// <param name="Error">
    /// What went wrong with it, when the tool said. It is drawn under the resource, in its row.
    /// </param>
    /// <param name="ExistingId">What already stands at its address outside the state, where the tool named it.</param>
    public sealed record ChangeRow(
        string Address, ChangeAction Action, IKubernetesObjectFields? Kubernetes, ChangeOutcome? Outcome, int? Seconds,
        string? Error = null, string? ExistingId = null)
    {
        /// <summary>A change an apply, an upgrade, a destroy or an uninstall made, with how it ended.</summary>
        public static ChangeRow Applied(IAppliedChangeFields change) =>
            new(change.Address, change.Action, change.Kubernetes, change.Outcome, change.Seconds, change.Error,
                change.ExistingId);
    }

    private bool Objects => Rows.Any(row => row.Kubernetes is not null);

    private bool Outcomes => Rows.Any(row => row.Outcome is not null);
}
