using Lembos.Orchestrator.GraphQL.Client;

namespace Lembos.Integrations.Ci;

/// <summary>What the platform answered: the artifact it holds for the build, new or already registered.</summary>
internal sealed record PublishedArtifact(Guid Id, string Coordinate, string Component, DateTimeOffset PublishedAt);

/// <summary>Registers one build.</summary>
internal static class ArtifactPublisher
{
    public static async Task<PublishedArtifact> PublishAsync(
        PlatformConnection connection,
        ArtifactPublication publication,
        HttpMessageHandler? transport,
        CancellationToken cancellationToken)
    {
        await using var session = await PlatformSession.OpenAsync(connection, transport, cancellationToken);
        var orchestrator = session.Orchestrator;

        var componentId = publication.ComponentId
                          ?? await ResolveComponentAsync(orchestrator, publication.Component, cancellationToken);

        var result = await orchestrator.PublishPipelineArtifact.ExecuteAsync(
            new PublishArtifactInput
            {
                ComponentId = componentId,
                Repository = publication.Repository,
                Digest = publication.Digest,
                Tag = publication.Tag,
                Provenance = new ArtifactProvenanceInput
                {
                    SourceRepository = publication.SourceRepository,
                    SourceCommit = publication.SourceCommit,
                    SourceRef = publication.SourceRef,
                    BuildRef = publication.BuildRef,
                    SignatureRef = publication.SignatureRef,
                    SbomRef = publication.SbomRef
                }
            },
            cancellationToken);

        var refused = $"The platform refused to register {publication.Repository}@{publication.Digest}";
        PlatformSession.ThrowOnErrors(result, refused);
        PlatformSession.ThrowOnRefusal(result.Data?.PublishArtifact, refused);

        var artifact = result.Data?.PublishArtifact.Artifact
                       ?? throw new PipelineFailure("The platform registered the artifact but returned nothing to read.");

        return new PublishedArtifact(
            artifact.Id, artifact.Coordinate, artifact.Component?.QualifiedName ?? publication.Component,
            artifact.PublishedAt);
    }

    private static async Task<Guid> ResolveComponentAsync(
        IOrchestratorClient orchestrator,
        string name,
        CancellationToken cancellationToken)
    {
        var result = await orchestrator.ResolvePipelineComponent.ExecuteAsync(name, cancellationToken);
        PlatformSession.ThrowOnErrors(result, $"The platform could not look up component '{name}'");

        return result.Data?.ComponentByName?.Id
               ?? throw new PipelineFailure(
                   $"No component is named '{name}'. Use the qualified name the Portal shows, such as "
                   + "'ordering/order-api', or the component's id.");
    }
}
