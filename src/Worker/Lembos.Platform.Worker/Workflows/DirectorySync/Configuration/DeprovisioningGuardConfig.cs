using Lembos.Core.Configuration;

namespace Lembos.Platform.Worker.Workflows.DirectorySync.Configuration;

/// <summary>How far a roster may shrink before the sync stops believing it (ADR010).</summary>
public sealed class DeprovisioningGuardConfig : IValidatableConfig
{
    public const string SectionName = "Directory:Deprovisioning";

    /// <summary>Below this many known accounts, only <see cref="MaxAbsolute"/> applies.</summary>
    public int MinimumRosterForRatio { get; set; } = 10;

    /// <summary>The largest share of known accounts one run may archive.</summary>
    public double MaxRatio { get; set; } = 0.2;

    /// <summary>The largest number one run may archive regardless of share.</summary>
    public int MaxAbsolute { get; set; } = 5;

    public IEnumerable<string> Validate()
    {
        if (MaxRatio is <= 0 or > 1)
        {
            yield return
                $"{SectionName}:MaxRatio is {MaxRatio}. It is a share of the known roster and must be "
                + "greater than 0 and at most 1 — above 1 can never be exceeded, which disables the ratio "
                + "limb of the guard entirely.";
        }

        if (MaxAbsolute < 0)
            yield return $"{SectionName}:MaxAbsolute is {MaxAbsolute}. Use 0 to refuse every departure.";

        if (MinimumRosterForRatio < 0)
            yield return $"{SectionName}:MinimumRosterForRatio is {MinimumRosterForRatio}, which is negative.";
    }

    /// <summary>
    /// Whether one run may archive <paramref name="leaverCount"/> of <paramref name="knownCount"/> accounts.
    /// </summary>
    public bool Permits(int knownCount, int leaverCount)
    {
        if (leaverCount is 0)
            return true;

        // An empty snapshot against a non-empty roster is never believed, whatever the thresholds say: it
        // is the signature of an auth failure or a truncated response, not of an organisation dissolving.
        if (leaverCount >= knownCount && knownCount > 0)
            return false;

        if (leaverCount > MaxAbsolute)
            return false;

        return knownCount < MinimumRosterForRatio || leaverCount <= knownCount * MaxRatio;
    }
}
