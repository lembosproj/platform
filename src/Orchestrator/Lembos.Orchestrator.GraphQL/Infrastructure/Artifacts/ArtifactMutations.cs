using DispatchR;
using Lembos.Orchestrator.Application.Infrastructure.Artifacts;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Infrastructure.Artifacts;

/// <remarks>Every mutation's payload holds the artifact, re-read by the input's id (see ADR009).</remarks>
[MutationType]
public static partial class ArtifactMutations
{
    /// <summary>Records a newly built artifact against its component.</summary>
    [Operation<PublishArtifactCommand>]
    public static Task<ArtifactPayload> PublishArtifactAsync(
        PublishArtifactCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            var id = await mediator.SendAsync<PublishArtifactCommand, Guid>(input, cancellationToken);
            return await Reread(id, mediator, cancellationToken);
        }, ArtifactPayload.Of, ArtifactPayload.Refused);

    /// <summary>Attaches a signature, making the artifact eligible to deploy.</summary>
    [Operation<RecordArtifactSignatureCommand>]
    public static Task<ArtifactPayload> RecordArtifactSignatureAsync(
        RecordArtifactSignatureCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RecordArtifactSignatureCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ArtifactPayload.Of, ArtifactPayload.Refused);

    [Operation<RecordArtifactSbomCommand>]
    public static Task<ArtifactPayload> RecordArtifactSbomAsync(
        RecordArtifactSbomCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RecordArtifactSbomCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ArtifactPayload.Of, ArtifactPayload.Refused);

    /// <summary>Holds the artifact back from deployment, with a reason.</summary>
    [Operation<QuarantineArtifactCommand>]
    public static Task<ArtifactPayload> QuarantineArtifactAsync(
        QuarantineArtifactCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<QuarantineArtifactCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ArtifactPayload.Of, ArtifactPayload.Refused);

    [Operation<ReleaseArtifactFromQuarantineCommand>]
    public static Task<ArtifactPayload> ReleaseArtifactFromQuarantineAsync(
        ReleaseArtifactFromQuarantineCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ReleaseArtifactFromQuarantineCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ArtifactPayload.Of, ArtifactPayload.Refused);

    /// <summary>Records that the artifact can no longer be fetched.</summary>
    [Operation<MarkArtifactUnavailableCommand>]
    public static Task<ArtifactPayload> MarkArtifactUnavailableAsync(
        MarkArtifactUnavailableCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<MarkArtifactUnavailableCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ArtifactPayload.Of, ArtifactPayload.Refused);
    private static async Task<ArtifactModel?> Reread(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetArtifactByIdQuery, ArtifactModel?>(
            new GetArtifactByIdQuery(id), cancellationToken);
}

public sealed record ArtifactPayload(ArtifactModel? Artifact, IReadOnlyList<IMutationError> Errors) : IPayload
{
    internal static ArtifactPayload Of(ArtifactModel? artifact) => new(artifact, []);

    internal static ArtifactPayload Refused(IReadOnlyList<IMutationError> errors) => new(null, errors);
}
