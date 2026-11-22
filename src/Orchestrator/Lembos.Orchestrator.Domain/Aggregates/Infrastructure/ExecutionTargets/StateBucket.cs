using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;

/// <summary>An S3 bucket the operator already has, where an AWS account's levels keep their state (ADR011).</summary>
/// <remarks>
/// An organisation keeps state here, and not with the platform, so that the state has the same access control and
/// retention policy as the resources it describes.
/// </remarks>
public sealed class StateBucket : StateStore
{
    public string BucketName { get; private set; } = null!;

    /// <summary>
    /// Where the bucket is: the one region a target really has. It is unrelated to the region the work provisions into,
    /// which comes from the slot.
    /// </summary>
    public string Region { get; private set; } = null!;

    // EF Core
    private StateBucket() { }

    public StateBucket(string bucketName, string region)
    {
        if (string.IsNullOrWhiteSpace(bucketName))
            throw new OrchestratorDomainException("A state bucket needs a name.");
        if (string.IsNullOrWhiteSpace(region))
            throw new OrchestratorDomainException("A state bucket needs the region it is in.");

        BucketName = bucketName.Trim();
        Region = region.Trim();
    }

    public override ExecutionTargetType KeptBy => ExecutionTargetType.AwsAccount;

    private protected override string What => "A state bucket is an S3 bucket, which only an AWS account keeps.";

    public override string ToString() => $"s3://{BucketName}";

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return BucketName;
        yield return Region;
    }
}
