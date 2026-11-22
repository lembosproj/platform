using Lembos.Core.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Environment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Application.Delivery.Instances;

/// <summary>An environment's foundation instance, kept as the version in force asks.</summary>
internal static class FoundationInstanceResolver
{
    /// <summary>
    /// The environment's foundation, asked to be what <paramref name="version"/> builds: made where there is none yet,
    /// brought back where a teardown took it, and left alone while it is being torn down.
    /// </summary>
    public static async ValueTask<FoundationInstance> EnsureAsync(
        Environment environment,
        EnvironmentVersion version,
        IEnvironmentInstanceRepository instances,
        Guid? actorId,
        CancellationToken ct)
    {
        var desired = EnvironmentDesiredState.ForFoundation(version);

        if (await instances.GetFoundationAsync(environment.Id, ct) is not { } foundation)
        {
            foundation = new FoundationInstance(environment.ToRef(), desired, environment.OwnerId, actorId);
            instances.Add(foundation);
            return foundation;
        }

        switch (foundation.Lifecycle)
        {
            case InstanceLifecycle.Terminated:
                foundation.Reinstate(desired, actorId);
                instances.Update(foundation);
                break;
            case InstanceLifecycle.Pending or InstanceLifecycle.Live when foundation.Desired != desired:
                foundation.SetDesiredState(desired, actorId);
                instances.Update(foundation);
                break;
        }

        return foundation;
    }

    /// <summary>
    /// The environment's foundation as it is now. Where there is none yet, it is made and asked to be what
    /// <paramref name="version"/> builds. What an existing foundation is asked to be is left alone. Work made now
    /// builds it later, and asks for what it should be at that time.
    /// </summary>
    public static async ValueTask<FoundationInstance> GetOrAddAsync(
        Environment environment,
        EnvironmentVersion version,
        IEnvironmentInstanceRepository instances,
        Guid? actorId,
        CancellationToken ct)
    {
        if (await instances.GetFoundationAsync(environment.Id, ct) is { } foundation)
            return foundation;

        foundation = new FoundationInstance(
            environment.ToRef(), EnvironmentDesiredState.ForFoundation(version), environment.OwnerId, actorId);
        instances.Add(foundation);
        return foundation;
    }
}
