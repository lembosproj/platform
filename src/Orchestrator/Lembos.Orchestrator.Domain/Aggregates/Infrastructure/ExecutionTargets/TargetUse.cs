namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;

/// <summary>
/// What is built on a target: the instances built through it, whose resources and state are in its place, and the
/// targets generated through it.
/// </summary>
/// <param name="Instances">How many instances not torn down were built through it.</param>
/// <param name="GeneratedTargets">The names of the targets an environment blueprint built through it.</param>
public sealed record TargetUse(int Instances, IReadOnlyList<string> GeneratedTargets)
{
    public static TargetUse None { get; } = new(0, []);

    public bool IsInUse => Instances > 0 || GeneratedTargets.Count > 0;

    /// <summary>
    /// What is built on it, as part of a sentence: "2 instances stand on it, and eks-dev is reached through it".
    /// </summary>
    public string Describe()
    {
        var parts = new List<string>(2);

        if (Instances > 0)
            parts.Add(Instances == 1 ? "1 instance stands on it" : $"{Instances} instances stand on it");

        if (GeneratedTargets.Count > 0)
        {
            parts.Add(GeneratedTargets.Count == 1
                ? $"{GeneratedTargets[0]} is reached through it"
                : $"{GeneratedTargets.Count} targets are reached through it ({string.Join(", ", GeneratedTargets)})");
        }

        return parts.Count == 0 ? "nothing stands on it" : string.Join(", and ", parts);
    }

    /// <summary>
    /// Why its place cannot change, as a sheet shows it beside the fields that name the place. Null when it can change.
    /// </summary>
    public string? WhyPlaceIsFixed =>
        IsInUse ? $"Where it is cannot change while {Describe()}: what was built there stays there." : null;

    /// <summary>Equal by the counts and names, in order, and not by which list instance holds the names.</summary>
    public bool Equals(TargetUse? other) =>
        other is not null && Instances == other.Instances && GeneratedTargets.SequenceEqual(other.GeneratedTargets);

    public override int GetHashCode() => HashCode.Combine(Instances, GeneratedTargets.Count);
}
