using Lembos.Core.Configuration;
using Lembos.Orchestrator.Infrastructure.Aws;

namespace Lembos.Orchestrator.Infrastructure.Transcripts;

/// <summary>Where step transcripts are kept, and for how long (ADR013).</summary>
public sealed class TranscriptsConfig : IValidatableConfig
{
    public const string SectionName = "Transcripts";

    public const string DiskStore = "Disk";
    public const string S3Store = "S3";

    /// <summary>
    /// <c>Disk</c> or <c>S3</c>: the chart's <c>transcripts.mode</c>, <c>simple</c> or <c>external</c>.
    /// </summary>
    /// <remarks>
    /// Changing it moves where new transcripts go. A transcript kept before stays where it was, and can be read only
    /// when that store is configured again.
    /// </remarks>
    public string Store { get; set; } = DiskStore;

    /// <summary>Where transcripts are kept on disk: a volume every Orchestrator replica mounts.</summary>
    /// <remarks>
    /// A container's <c>/tmp</c> is lost with the container, so outside development the Orchestrator refuses to keep
    /// transcripts in the default. The default exists so that a host started without the contract can start.
    /// </remarks>
    public string Directory { get; set; } = DefaultDirectory;

    public static readonly string DefaultDirectory = Path.Combine(Path.GetTempPath(), "lembos-transcripts");

    /// <summary>How long a finished transcript is kept, from when its step ended. Zero keeps every one.</summary>
    /// <remarks>
    /// Zero here rather than the default of the contract's <c>transcripts:retention</c>, so a host started without the
    /// contract removes nothing.
    /// </remarks>
    public TimeSpan Retention { get; set; } = TimeSpan.Zero;

    public S3TranscriptsConfig S3 { get; set; } = new();

    public bool UsesS3 => string.Equals(Store, S3Store, StringComparison.OrdinalIgnoreCase);

    public IEnumerable<string> Validate()
    {
        if (!string.Equals(Store, DiskStore, StringComparison.OrdinalIgnoreCase) && !UsesS3)
        {
            yield return $"{SectionName}:Store is '{Store}'. It must be {DiskStore} or {S3Store}.";
        }

        // A negative age would make every transcript due the moment its step ended.
        if (Retention < TimeSpan.Zero)
            yield return $"{SectionName}:Retention is {Retention}. It must be zero, to keep every transcript, or more.";

        if (UsesS3)
        {
            foreach (var problem in S3.Validate())
                yield return problem;

            yield break;
        }

        if (string.IsNullOrWhiteSpace(Directory))
        {
            yield return $"{SectionName}:{nameof(Directory)} is empty. Remove it to take the default, or give a path.";
        }
        else if (!Path.IsPathFullyQualified(Directory))
        {
            yield return
                $"{SectionName}:{nameof(Directory)} is '{Directory}', which is relative. It would resolve against "
                + "whichever directory the Orchestrator was started from; give an absolute path.";
        }
    }
}

/// <summary>An S3-compatible bucket: S3 itself, MinIO, Google Cloud Storage's interoperability endpoint.</summary>
/// <remarks>
/// The platform's own bucket, configured with the deployment and not chosen from the execution targets (ADR013).
/// </remarks>
public sealed class S3TranscriptsConfig
{
    private const string Section = $"{TranscriptsConfig.SectionName}:S3";

    public string Bucket { get; set; } = string.Empty;

    /// <summary>Prepended to every key, so the bucket can be shared. Ends in <c>/</c> when it names a folder.</summary>
    public string Prefix { get; set; } = "transcripts/";

    /// <summary>The region for S3 itself, or the signing region for an endpoint in <see cref="ServiceUrl"/>.</summary>
    public string Region { get; set; } = string.Empty;

    /// <summary>The endpoint of a store that is not AWS, such as MinIO or GCS. Empty for S3 itself.</summary>
    public string ServiceUrl { get; set; } = string.Empty;

    public bool ForcePathStyle { get; set; }

    /// <summary>
    /// Empty uses the identity the pod runs as, such as a workload identity. With <see cref="RoleArn"/>, the keys are
    /// the identity the role is assumed from.
    /// </summary>
    public string AccessKeyId { get; set; } = string.Empty;

    public string SecretAccessKey { get; set; } = string.Empty;

    /// <summary>
    /// A role to assume for the bucket, for example one in another account. It is assumed from the keys where given,
    /// otherwise from the pod's own identity, and renewed before it expires.
    /// </summary>
    public string RoleArn { get; set; } = string.Empty;

    public string ExternalId { get; set; } = string.Empty;

    internal IEnumerable<string> Validate()
    {
        if (string.IsNullOrWhiteSpace(Bucket))
            yield return $"{Section}:Bucket is empty. The S3 store needs a bucket to keep transcripts in.";

        if (string.IsNullOrWhiteSpace(Region) && string.IsNullOrWhiteSpace(ServiceUrl))
        {
            yield return $"{Section}:Region and {Section}:ServiceUrl are both empty. S3 itself needs its region; "
                         + "another store needs its endpoint.";
        }

        if (!string.IsNullOrWhiteSpace(ServiceUrl) && !Uri.TryCreate(ServiceUrl, UriKind.Absolute, out _))
            yield return $"{Section}:ServiceUrl is '{ServiceUrl}', which is not an absolute URL.";

        // One without the other signs every request with half a credential, which the store refuses on the first
        // seal — long after startup said nothing.
        if (string.IsNullOrWhiteSpace(AccessKeyId) != string.IsNullOrWhiteSpace(SecretAccessKey))
        {
            yield return $"{Section}:AccessKeyId and {Section}:SecretAccessKey must be given together, or both "
                         + "left empty to use the pod's own identity.";
        }

        // An external ID belongs to a role's trust policy; without a role it would be sent nowhere, and the operator
        // who wrote it would believe the bucket was reached through one.
        if (!string.IsNullOrWhiteSpace(ExternalId) && string.IsNullOrWhiteSpace(RoleArn))
            yield return $"{Section}:ExternalId is set, but {Section}:RoleArn is empty. It is only sent when assuming a role.";
    }

    /// <summary>How the Orchestrator reaches the bucket: a named role, else the keys, else its own identity.</summary>
    internal AwsAccess Access() =>
        new(
            !string.IsNullOrWhiteSpace(RoleArn) ? AwsAccessMethod.AssumeRole
            : !string.IsNullOrWhiteSpace(AccessKeyId) ? AwsAccessMethod.StaticKeys
            : AwsAccessMethod.Ambient,
            // What the bucket owner's CloudTrail shows the platform's sessions as.
            SessionName: "lembos-transcripts",
            Region: Region,
            EndpointUrl: ServiceUrl,
            AccessKeyId: AccessKeyId,
            SecretAccessKey: SecretAccessKey,
            RoleArn: RoleArn,
            ExternalId: ExternalId);
}
