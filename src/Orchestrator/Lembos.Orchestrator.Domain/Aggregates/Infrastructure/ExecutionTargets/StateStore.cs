using Lembos.Core;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;

/// <summary>
/// Where a target keeps the state of its levels. There is one record per type of target that keeps state: an AWS
/// account's <see cref="StateBucket"/>, an Azure subscription's <see cref="AzureStateStorage"/>, a GCP project's
/// <see cref="GcsStateBucket"/>.
/// </summary>
/// <remarks>
/// A target takes one value that says which type of target keeps it. A target of another type refuses it, so a caller
/// does not choose among one parameter per type.
/// </remarks>
public abstract class StateStore : ValueObject
{
    public abstract ExecutionTargetType KeptBy { get; }

    /// <summary>What it is and what keeps it, as a refusal shows: <c>A state bucket is an S3 bucket, …</c>.</summary>
    private protected abstract string What { get; }

    internal OrchestratorDomainException RefusedBy(QualifiedName name, ExecutionTargetType type) =>
        new($"{What} '{name}' is {Article.Before(type)}.");
}
