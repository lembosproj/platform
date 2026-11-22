using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using DeliveryEnvironment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Application.Automation.Workflows.Releases;

/// <summary>
/// Says why no release of these subjects into an environment may deploy or be approved now: their releases are
/// suspended there, or the environment is frozen (ADR015). The destinations, the approving commands and the API all
/// give this one answer.
/// </summary>
/// <remarks>
/// An approval is what lets a destination or a plan deploy. Neither a suspension nor a freeze lets anything new
/// deploy. An approval given during the hold would deploy the moment the hold was lifted, on a decision taken before
/// the reason for the hold was understood. What is already applying finishes.
/// </remarks>
public sealed class ReleaseHoldCheck(IInstanceSpecReader specs, IEnvironmentReader environments)
{
    public async Task<string?> WhyAsync(
        IReadOnlyCollection<Guid> subjectIds,
        Guid environmentId,
        CancellationToken cancellationToken)
    {
        if (await environments.GetAsync(environmentId, cancellationToken) is not { } environment)
            return null;

        foreach (var subjectId in subjectIds)
        {
            if (await specs.GetBySubjectIdAsync(subjectId, cancellationToken) is { } spec
                && spec.SuspendsReleasesInto(environment.Id, environment.Stage))
            {
                return Suspended(spec, environment) + " Resume them before agreeing to anything they deploy there.";
            }
        }

        return environment.ReleasesFrozen
            ? Frozen(environment) + " Lift the freeze before agreeing to anything deploying there."
            : null;
    }

    /// <summary>The suspension, in the words a release waiting on it shows.</summary>
    internal static string Suspended(InstanceSpec spec, DeliveryEnvironment environment) =>
        $"Releases are suspended into {environment.Name} — {spec.ReleaseSuspensionReason?.TrimEnd('.')}.";

    /// <summary>The freeze, in the words a release waiting on it shows.</summary>
    internal static string Frozen(DeliveryEnvironment environment) =>
        $"Releases into {environment.Name} are frozen — {environment.ReleaseFreezeReason?.TrimEnd('.')}.";
}
