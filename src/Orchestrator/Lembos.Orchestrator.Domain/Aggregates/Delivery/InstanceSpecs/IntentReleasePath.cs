using DeliveryEnvironment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;

/// <summary>
/// The path a spec version's release walks when the version declares none: the environments its intent names, a stage
/// at a time, lowest first. Null for a version that names nowhere (see ADR015).
/// </summary>
public static class IntentReleasePath
{
    /// <param name="environments">
    /// The environments the intent names. One the intent names and this list lacks is left out.
    /// </param>
    public static ReleaseGraph? For(PlacementIntent? intent, IReadOnlyCollection<DeliveryEnvironment> environments)
    {
        ArgumentNullException.ThrowIfNull(environments);

        if (intent is null || intent.Entries.Count == 0)
            return null;

        var stops = intent.Entries
            .Select(entry => environments.FirstOrDefault(environment => environment.Id == entry.EnvironmentRef.Id))
            .OfType<DeliveryEnvironment>()
            .DistinctBy(environment => environment.Id)
            .Select(environment => new StagedStop(environment.ToRef(), KeyOf(environment), environment.Stage.Order))
            .ToList();

        return stops.Count == 0 ? null : StagedReleasePath.For(stops);
    }

    /// <summary>A node's key, made from its environment's name. The release's destinations use the same key.</summary>
    public static string KeyOf(DeliveryEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);

        return environment.Name.ToString().Replace('/', '-').ToLowerInvariant();
    }
}
