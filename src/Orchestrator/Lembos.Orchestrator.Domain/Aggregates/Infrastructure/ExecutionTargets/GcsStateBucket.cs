using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;

/// <summary>
/// Where levels keep their state in a GCP project: a Cloud Storage bucket in a location. It is the GCP twin of an AWS
/// account's <see cref="StateBucket"/>.
/// </summary>
/// <remarks>Only the location is required. The platform names and makes the rest on first use (ADR011).</remarks>
public sealed class GcsStateBucket : StateStore
{
    /// <summary>
    /// Where the bucket is, as Cloud Storage writes it: a region such as <c>EUROPE-WEST1</c>, or a multi-region such as
    /// <c>EU</c>. It is unrelated to the region the work provisions into, which comes from the slot.
    /// </summary>
    public string Location { get; private set; } = null!;

    /// <summary>3 to 63 lower-case letters, digits, hyphens and underscores, unique across Cloud Storage.</summary>
    public string? BucketName { get; private set; }

    // EF Core
    private GcsStateBucket() { }

    public GcsStateBucket(string location, string? bucketName = null)
    {
        Location = string.IsNullOrWhiteSpace(location)
            ? throw new OrchestratorDomainException("A Cloud Storage state bucket needs the location it is in — EU, or europe-west1, say.")
            : LocationOf(location.Trim());
        BucketName = string.IsNullOrWhiteSpace(bucketName) ? null : NameOf(bucketName.Trim());
    }

    public override ExecutionTargetType KeptBy => ExecutionTargetType.GcpProject;

    private protected override string What => "A Cloud Storage state bucket is a GCP project's, which only a GCP project keeps.";

    public override string ToString() => BucketName is null ? $"a bucket made in {Location}" : $"gs://{BucketName}";

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Location;
        yield return BucketName;
    }

    private static string LocationOf(string given) =>
        given.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') && char.IsAsciiLetter(given[0])
            ? given.ToUpperInvariant()
            : throw new OrchestratorDomainException(
                $"'{given}' is not a Cloud Storage location. One is a region such as europe-west1, or a multi-region such as EU.");

    /// <remarks>
    /// No dots: a bucket named with one needs its domain verified first, and a bucket made for state has no reason to.
    /// </remarks>
    private static string NameOf(string name) =>
        name.Length is >= 3 and <= 63
        && name.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '-' or '_')
        && char.IsAsciiLetterOrDigit(name[0]) && char.IsAsciiLetterOrDigit(name[^1])
        && !name.StartsWith("goog", StringComparison.Ordinal) && !name.Contains("google", StringComparison.Ordinal)
            ? name
            : throw new OrchestratorDomainException(
                $"'{name}' is not a valid state bucket name. One is 3 to 63 lower-case letters, digits, hyphens and "
                + "underscores, starting and ending with a letter or digit, and neither starting with goog nor holding google.");
}
