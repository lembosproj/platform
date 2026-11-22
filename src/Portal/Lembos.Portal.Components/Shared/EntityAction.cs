namespace Lembos.Portal.Components.Shared;

/// <summary>
/// One command a detail page offers.
/// </summary>
/// <param name="Permission">
/// The permission that the contract behind it declares: a <c>PermissionNames</c> constant, so the gate and the
/// enforcement cannot name different things. Never a role. Roles here are display containers whose permission sets can
/// be edited at runtime. A UI keyed on a role shows the wrong thing as soon as somebody changes the role's scope, and
/// shows it with confidence.
/// </param>
/// <param name="Destructive">
/// Whether it changes what the platform will do, not only what the platform says about itself. Archiving does;
/// renaming does not. A destructive action is drawn apart from the routine actions and coloured, so that nobody hits
/// it by accident.
/// </param>
/// <param name="DisabledReason">
/// Why this action cannot be taken right now, when the reason is a property of the platform and not of the reader.
/// When it is set, the entry is shown, cannot be selected, and carries this sentence.
/// <para>
/// Disabled, not hidden, which is the opposite of what <see cref="Permission"/> does, because the two say different
/// things. A permission the reader lacks is not their concern, and hiding the action tells them nothing they need. An
/// action that the <em>platform</em> allows nobody is a fact about how this installation is configured. A missing
/// entry would say that the platform cannot do it at all. In directory-sourced mode, "you cannot rename people here"
/// is the answer, and it is only useful if it is visible where somebody looks for the rename.
/// </para>
/// </param>
/// <remarks>
/// Hiding an action is not enforcement and does not claim to be. The Orchestrator refuses the request anyway, and that
/// is what makes hiding safe. Hiding is about not offering somebody an action that will be refused.
/// </remarks>
public sealed record EntityAction(
    string Label,
    string Icon,
    string Permission,
    Func<Task> Invoke,
    bool Destructive = false,
    string? DisabledReason = null);
