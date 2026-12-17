using DispatchR;
using Lembos.Orchestrator.Application.Catalog.Docs;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Catalog.Docs;

/// <remarks>The Worker's half of a documentation read. Setting a source is each entity's own mutation.</remarks>
[MutationType]
public static partial class DocumentationMutations
{
    /// <summary>Keeps files of a running documentation read. The payload counts the files kept.</summary>
    [Operation<StageDocumentationFilesCommand>]
    public static Task<CountPayload> StageDocumentationFilesAsync(
        StageDocumentationFilesCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<StageDocumentationFilesCommand, int>(input, cancellationToken),
            CountPayload.Of,
            CountPayload.Refused);

    /// <summary>
    /// Records how a documentation read ended. The payload's count is one where it was recorded, and zero where the read
    /// was no longer the one running.
    /// </summary>
    [Operation<RecordDocumentationReadCommand>]
    public static Task<CountPayload> RecordDocumentationReadAsync(
        RecordDocumentationReadCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<RecordDocumentationReadCommand, bool>(input, cancellationToken) ? 1 : 0,
            CountPayload.Of,
            CountPayload.Refused);
}
