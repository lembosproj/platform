using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;

/// <summary>
/// What the latest drift check found at a placement (ADR005): how much changed outside Lembos, what, and when.
/// </summary>
/// <param name="Checked">
/// The group execution that made the deployment it checked. The finding counts only while that deployment has not
/// ended.
/// </param>
/// <param name="MadeBy">The drift check that found it: its group execution.</param>
/// <param name="Count">How many resources it found changed or gone outside Lembos.</param>
/// <param name="Fingerprint">
/// What it found, as one digest of each resource that changed, is gone or is extra, and the names of what changed in
/// it. The same drift found again has the same digest, so its owners are told about it once. Null when nothing was
/// found, and for a finding kept before fingerprints were recorded.
/// </param>
public sealed record DriftFinding(EntityRef Checked, EntityRef MadeBy, DateTimeOffset CheckedAt, int Count, string? Fingerprint = null)
{
    public bool FoundDrift => Count > 0;
}
