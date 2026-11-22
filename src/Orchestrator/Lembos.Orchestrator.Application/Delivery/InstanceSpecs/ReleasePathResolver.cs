using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using DeliveryEnvironment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Application.Delivery.InstanceSpecs;

/// <summary>Works out the path a spec version's release walks (ADR015).</summary>
internal static class ReleasePathResolver
{
    /// <summary>
    /// The path a spec version's release walks. It is the path the version declares. Without one, it is the path
    /// that the version's intent implies: its environments, one stage at a time (ADR015). Null when there is no
    /// version or the version names no environment, because then there is nothing to walk.
    /// </summary>
    internal static async Task<ReleaseGraph?> OfAsync(
        InstanceSpecVersion? version,
        IEnvironmentReader environments,
        CancellationToken ct)
    {
        if (version is null)
            return null;

        if (version.ReleaseGraph is { } declared)
            return declared;

        if (version.Intent is not { Entries.Count: > 0 } intent)
            return null;

        var named = new List<DeliveryEnvironment>();

        foreach (var entry in intent.Entries)
        {
            if (await environments.GetAsync(entry.EnvironmentRef.Id, ct) is { } environment)
                named.Add(environment);
        }

        return IntentReleasePath.For(intent, named);
    }
}
