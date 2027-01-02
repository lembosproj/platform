using System.Security.Cryptography;
using System.Text;
using Lembos.Core.Automation;
using Lembos.Platform.Worker.Tools.Execution;

namespace Lembos.Platform.Worker.Tools.Helm.Infrastructure;

/// <summary>
/// Adds what changed in the cluster to the difference between two manifests, for a chart whose version is redeployed
/// (ADR012). The manifests of one version are the same, so without this the upgrade would be skipped, and what
/// changed outside Lembos would stay.
/// </summary>
/// <remarks>
/// The fingerprint names each object and what differs in it, and never the values. Whatever a field was changed to, the
/// upgrade puts back the same value, and that is what a person approved.
/// </remarks>
internal static class DriftPutBack
{
    /// <summary>
    /// The changes an upgrade puts back: an object it updates or makes again. An extra object is not the chart's, and
    /// an object the upgrade deletes is not put back.
    /// </summary>
    public static IReadOnlyList<DriftedResource> Of(DriftFindings found, DiffFindings difference)
    {
        var deleted = (difference.Changes ?? [])
            .Where(change => change.Action == ChangeAction.Delete)
            .Select(change => change.Address)
            .ToHashSet(StringComparer.Ordinal);

        return
        [
            .. found.Drifted.Where(resource =>
                resource.Change is DriftChange.Changed or DriftChange.Gone && !deleted.Contains(resource.Address))
        ];
    }

    /// <param name="difference">What differs between the two manifests.</param>
    /// <param name="drifted">What <see cref="Of"/> found.</param>
    public static DiffFindings Add(DiffFindings difference, IReadOnlyList<DriftedResource> drifted)
    {
        if (drifted.Count == 0)
            return difference;

        var planned = (difference.Changes ?? []).ToDictionary(change => change.Address, StringComparer.Ordinal);
        var added = drifted.Where(resource => !planned.ContainsKey(resource.Address)).ToList();
        var (listed, omitted) = PlannedChange.Bounded(planned.Values.Concat(added.Select(resource => new PlannedChange(
            resource.Address,
            resource.Change == DriftChange.Gone ? ChangeAction.Create : ChangeAction.Update,
            resource.Kubernetes))));

        var drift = drifted
            .Select(resource => $"{resource.Address} {resource.Change} {string.Join(',', resource.Attributes)}")
            .Order(StringComparer.Ordinal);

        return new DiffFindings(
            HasChanges: true,
            difference.ObjectsChanged + added.Count,
            Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{difference.Fingerprint}\n{string.Join('\n', drift)}"))),
            listed,
            difference.Omitted + omitted);
    }

    /// <summary>One line per object, for the diff's transcript.</summary>
    public static IEnumerable<string> Lines(IReadOnlyList<DriftedResource> drifted) =>
        drifted.Select(resource => resource.Change == DriftChange.Gone
            ? $"{resource.Address}: deleted outside Lembos. It is made again."
            : $"{resource.Address}: changed outside Lembos at {string.Join(", ", resource.Attributes)}. It is put back.");
}
