using Lembos.Core.Automation;
using Lembos.Orchestrator.GraphQL.Client;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared.Workflows;

public partial class WorkflowStepReport : ComponentBase
{
    [Parameter, EditorRequired] public IWorkflowStepFields Step { get; set; } = null!;

    /// <summary>What the group's deployment published, for the step that read it.</summary>
    [Parameter] public IReadOnlyList<IGroupOutputFields> Outputs { get; set; } = [];

    /// <summary>
    /// Whether a list of changes takes the pane's height. It is shown in place of the log, not over it.
    /// </summary>
    [Parameter] public bool Fills { get; set; }

    /// <summary>
    /// Whether a list of changes is drawn at its whole height, for a sheet that scrolls itself. A box of its own that
    /// scrolls inside the sheet's scroll would leave two scrollbars to find a change with.
    /// </summary>
    [Parameter] public bool Whole { get; set; }

    /// <summary>
    /// Whether a policy's row offers its decision where the server says the reader may decide. That is only on the
    /// attempt a person acts on. It is never on an earlier attempt, nor where the report is read somewhere else.
    /// </summary>
    [Parameter] public bool CanAct { get; set; }

    /// <summary>Whether an action is in progress, so the form waits for it.</summary>
    [Parameter] public bool Acting { get; set; }

    /// <summary>
    /// Sends what the reader decided, for every policy at once, and returns whether it was recorded. Where it was not
    /// recorded, the choices are kept, so the reader can read the refusal and send the form again.
    /// </summary>
    [Parameter] public Func<StepDecisions, Task<bool>>? Decide { get; set; }

    /// <summary>What a no does here, shown beside the reason it asks for.</summary>
    [Parameter] public string RejectConsequence { get; set; } = "Nothing after this step happens.";

    private const string Approves = nameof(PolicyDecision.Approve);
    private const string Rejects = nameof(PolicyDecision.Reject);

    /// <summary>
    /// A row the reader decides nothing for. Every row starts here, and a choice that is taken back returns the row
    /// here.
    /// </summary>
    private const string Undecided = "Undecided";

    /// <summary>
    /// What the reader chose on each row, until they send it. Nothing is chosen for them. If each row sent its own
    /// decision, with Approve beside Reject, one wrong press would send the wrong one. So the reader chooses on each
    /// row, and the choices are sent together.
    /// </summary>
    private readonly Dictionary<Guid, string> _chosen = [];

    private string? _note;

    /// <summary>
    /// The step the choices are for. Another step, or the same step in another attempt, starts with no choices.
    /// </summary>
    private Guid? _choosingFor;

    protected override void OnParametersSet()
    {
        if (_choosingFor == Step.Id)
            return;

        _choosingFor = Step.Id;
        _chosen.Clear();
        _note = null;
    }

    private bool RefusesAny => _chosen.ContainsValue(Rejects);

    private bool CanSubmit => !Acting && _chosen.Count > 0 && (!RefusesAny || !string.IsNullOrWhiteSpace(_note));

    /// <summary>Whether the reader may decide this row now, as the server says.</summary>
    private bool Deciding(ApprovalRowView row) => CanAct && (row.CanApprove || row.CanReject);

    private string ChoiceOf(Guid policyId) => _chosen.GetValueOrDefault(policyId) ?? Undecided;

    private EventCallback<string?> ChoiceChanged(Guid policyId) =>
        EventCallback.Factory.Create<string?>(this, choice =>
        {
            if (choice is null or Undecided)
                _chosen.Remove(policyId);
            else
                _chosen[policyId] = choice;
        });

    private async Task SubmitAsync()
    {
        if (Decide is null || !CanSubmit)
            return;

        var decided = new StepDecisions(
            [.. _chosen.Select(choice => new PolicyDecisionInput { PolicyId = choice.Key, Decision = choice.Value })],
            string.IsNullOrWhiteSpace(_note) ? null : _note.Trim(),
            RefusesAny);

        if (await Decide(decided))
        {
            _chosen.Clear();
            _note = null;
        }
    }

    /// <summary>
    /// A policy's row among a policy step's approvals: what it asks, how many agreed and who, and what the reader may
    /// do.
    /// </summary>
    /// <param name="Count">
    /// "1 of 2" once the step asked. "asks 2" where it never asked, as in a preview. "released" for a policy suspended
    /// or archived while the step waited.
    /// </param>
    /// <param name="Tone">How the count is drawn: waiting, met, or refused.</param>
    private sealed record ApprovalRowView(
        Guid PolicyId,
        string PolicyName,
        string Count,
        string Tone,
        string Asks,
        bool CanApprove,
        bool CanReject,
        string? CannotApproveBecause,
        IReadOnlyList<GivenView> Given);

    /// <summary>One person who agreed for a policy.</summary>
    private sealed record GivenView(IActorFields? By, DateTimeOffset At, string? Comment);

    /// <summary>
    /// A row for each policy that asks people to agree. The rows are the approvals the step collected. For a step that
    /// never asked, such as a preview's, they are what the server says the verdicts ask for.
    /// </summary>
    private IReadOnlyList<ApprovalRowView> ApprovalRows(IPolicyReportFields policy)
    {
        if (policy.Approvals is IPolicyApprovalsFields approvals)
        {
            return
            [
                .. approvals.Owed.Select(row => new ApprovalRowView(
                    row.PolicyId,
                    row.PolicyName,
                    $"{Math.Min(row.Collected, row.Required)} of {row.Required}",
                    approvals.RejectedFor == row.PolicyId ? "fail"
                        : row.Outstanding == 0 ? "pass"
                        : Step.Status == StepStatus.Waiting ? "warn" : "quiet",
                    ApprovalVocabulary.Asks(row.Required, row.Scope.ToString()),
                    row.CanApprove,
                    row.CanReject,
                    row.CannotApproveBecause,
                    [.. row.Approvals.Select(given => new GivenView(given.ApprovedBy, given.ApprovedAt, given.Comment))])),
                // Still named, so the step does not read as agreed to by somebody: it says why nobody was needed.
                .. approvals.Released.Select(released => new ApprovalRowView(
                    released.PolicyId,
                    released.PolicyName,
                    "released",
                    "quiet",
                    released.Because,
                    CanApprove: false,
                    CanReject: false,
                    CannotApproveBecause: null,
                    []))
            ];
        }

        return
        [
            .. policy.Asks.Select(asked => new ApprovalRowView(
                asked.PolicyId,
                asked.PolicyName,
                $"asks {asked.Required}",
                "quiet",
                ApprovalVocabulary.Asks(asked.Required, asked.Scope.ToString()),
                CanApprove: false,
                CanReject: false,
                CannotApproveBecause: null,
                []))
        ];
    }
}

/// <summary>What a person decided at a policy step, every policy at once.</summary>
/// <param name="Note">The reason where any decision is a no, else a comment kept with each agreement.</param>
/// <param name="RefusesAny">Whether any decision is a no, which rejects the step.</param>
public sealed record StepDecisions(IReadOnlyList<PolicyDecisionInput> Decisions, string? Note, bool RefusesAny);
