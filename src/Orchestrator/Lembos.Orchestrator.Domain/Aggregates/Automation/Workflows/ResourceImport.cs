using Lembos.Core.Automation;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;

/// <summary>
/// A resource brought under the tool's state where it already stands: an <c>import</c> block of the root module
/// (ADR012). A person asks for it when an apply found the resource there outside the state.
/// </summary>
/// <param name="Address">The resource's address in the root module, as the tool named it.</param>
/// <param name="Id">The ID the provider imports it by, as the tool's error named it.</param>
/// <param name="Replace">
/// Whether the plan also replaces it, destroying what stands and making it again, for a resource a failed create may
/// have left broken. The plan shows the replacement, so approval sees the destroy.
/// </param>
public sealed record ResourceImport(string Address, string Id, bool Replace = false)
{
    public string Address { get; } = string.IsNullOrWhiteSpace(Address)
        ? throw new OrchestratorDomainException("An import names the address it brings the resource under.")
        : Address;

    public string Id { get; } = string.IsNullOrWhiteSpace(Id)
        ? throw new OrchestratorDomainException("An import names the ID of what it brings under the state.")
        : Id;
}

/// <summary>What to do about a resource an apply found standing outside the tool's state (ADR012).</summary>
public enum AdoptionChoice
{
    /// <summary>Import it as it stands: an interrupted try of this work was making it.</summary>
    Adopt = 1,

    /// <summary>
    /// Retry first, or import it and replace it: earlier work at the instance failed to make it, so the cloud may remove
    /// it on its own, or it may be left broken.
    /// </summary>
    RetryOrReplace = 2,

    /// <summary>Neither: Lembos did not make it, so it is removed at the cloud or imported by hand.</summary>
    Neither = 3
}

/// <summary>
/// Whether what stands at an address outside the tool's state is the instance's own: something an earlier try of work at
/// the same instance was making when it stopped, in this workflow or an earlier one. Only that is adopted, so an
/// adoption never brings under an instance — and so under its teardown — a resource that something other than Lembos
/// made.
/// </summary>
/// <remarks>
/// Two ways leave a resource standing that the state does not know (finding 38 of the AKS install test of 1.0.0): a
/// worker killed while its apply ran, before the tool wrote what it had made, which the same group records as an
/// interruption; and a create the cloud failed after making the resource, which earlier work records as a failed or
/// unfinished change. Steps are read by their report's type, so a plan and an apply are told apart whichever tool ran.
/// The suggestion a run shows and the refusal a retry gives are both this one rule.
/// </remarks>
public static class Adoption
{
    /// <param name="failing">The group execution whose apply found the resource standing.</param>
    /// <param name="earlier">The other ended group executions at the same instance, of any workflow.</param>
    public static AdoptionChoice Choose(string address, GroupExecution failing, IEnumerable<GroupExecution> earlier)
    {
        var interruptedMakingIt = failing.Interruptions > 0
                                  && failing.Steps.Any(step => step.Report is PlanReport { Changes: { } planned }
                                                               && planned.Any(change => change.Address == address && Makes(change.Action)));

        if (interruptedMakingIt)
            return AdoptionChoice.Adopt;

        var earlierWasMakingIt = earlier.Any(execution => execution.Steps.Any(step =>
            step.Report is ApplyReport { Changes: { } applied }
            && applied.Any(change => change.Address == address && Makes(change.Action)
                                     && change.Outcome is ChangeOutcome.Failed or ChangeOutcome.Unfinished)));

        return earlierWasMakingIt ? AdoptionChoice.RetryOrReplace : AdoptionChoice.Neither;
    }

    /// <returns>Null where the resource is the instance's own; otherwise why it is not adopted, for the person asking.</returns>
    public static string? WhyNot(string address, GroupExecution failing, IEnumerable<GroupExecution> earlier) =>
        Choose(address, failing, earlier) == AdoptionChoice.Neither ? NotOurs(address) : null;

    /// <summary>Why a resource Lembos did not make is neither adopted nor replaced.</summary>
    public static string NotOurs(string address) =>
        $"Lembos did not make what stands at '{address}': no earlier work at this instance was making it when it stopped. "
        + "Adopting it would put it under this instance, and the instance's teardown would destroy it. Import it by "
        + "hand if that is meant, or remove it and retry.";

    private static bool Makes(ChangeAction action) => action is ChangeAction.Create or ChangeAction.Replace;
}
