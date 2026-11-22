using DispatchR;
using Lembos.Orchestrator.Application.Infrastructure.Artifacts;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Infrastructure.Artifacts;

/// <remarks>Every mutation returns the artifact, re-read by the input's id (see ADR009).</remarks>
[MutationType]
public static partial class ArtifactMutations
{
    /// <summary>Records a newly built artifact against its component.</summary>
    [Operation<PublishArtifactCommand>]
    public static async Task<ArtifactModel?> PublishArtifactAsync(
        PublishArtifactCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        var id = await mediator.SendAsync<PublishArtifactCommand, Guid>(input, cancellationToken);
        return await Reread(id, mediator, cancellationToken);
    }

    /// <summary>Attaches a signature, making the artifact eligible to deploy.</summary>
    [Operation<RecordArtifactSignatureCommand>]
    public static async Task<ArtifactModel?> RecordArtifactSignatureAsync(
        RecordArtifactSignatureCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RecordArtifactSignatureCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<RecordArtifactSbomCommand>]
    public static async Task<ArtifactModel?> RecordArtifactSbomAsync(
        RecordArtifactSbomCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RecordArtifactSbomCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Holds the artifact back from deployment, with a reason.</summary>
    [Operation<QuarantineArtifactCommand>]
    public static async Task<ArtifactModel?> QuarantineArtifactAsync(
        QuarantineArtifactCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<QuarantineArtifactCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<ReleaseArtifactFromQuarantineCommand>]
    public static async Task<ArtifactModel?> ReleaseArtifactFromQuarantineAsync(
        ReleaseArtifactFromQuarantineCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ReleaseArtifactFromQuarantineCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Records that the artifact can no longer be fetched.</summary>
    [Operation<MarkArtifactUnavailableCommand>]
    public static async Task<ArtifactModel?> MarkArtifactUnavailableAsync(
        MarkArtifactUnavailableCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<MarkArtifactUnavailableCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }
    private static async Task<ArtifactModel?> Reread(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetArtifactByIdQuery, ArtifactModel?>(
            new GetArtifactByIdQuery(id), cancellationToken);
}
