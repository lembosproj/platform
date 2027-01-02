using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;

/// <summary>What a release does about one placement its version no longer names.</summary>
public enum ReleaseDepartureAction
{
    /// <summary>A component's placement, uninstalled by a teardown group of the release.</summary>
    Uninstall = 1,

    /// <summary>A resource's placement, destroyed as the retention of the spec version that placed it allows.</summary>
    Destroy = 2,

    /// <summary>
    /// Left in place, and the release says so: retention protects it, or something still running beside it depends on
    /// it.
    /// </summary>
    Kept = 3
}

/// <summary>
/// A placement a release's version no longer names: the release takes it away by a teardown group, or leaves it and
/// says why (ADR005).
/// </summary>
/// <param name="AfterStage">
/// Whether it goes once the release has reached its environment rather than as the release starts. The version still
/// runs there in other slots, so what it leaves is taken away only once what replaces it is deployed.
/// </param>
/// <param name="Retention">
/// What may be done to a resource's placement: the retention of the version that placed it.
/// </param>
/// <param name="Grace">How long the teardown waits before it destroys anything; null for no wait.</param>
public sealed record ReleaseDeparture(
    EntityRef SubjectRef,
    Guid WorkloadInstanceId,
    Guid EnvironmentId,
    string? EnvironmentName,
    string SlotName,
    ReleaseDepartureAction Action,
    string Detail,
    bool AfterStage,
    RetentionPolicy? Retention = null,
    TimeSpan? Grace = null);
