using Lembos.Core.Execution;
using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Hosting;
using Lembos.Platform.Worker.Tools.Execution.Artifacts;
using Lembos.Platform.Worker.Workflows.Checks.Infrastructure;
using StrawberryShake;
using Temporalio.Activities;

namespace Lembos.Platform.Worker.Workflows.Documentation;

public static class DocumentationActivityNames
{
    public const string Read = "documentation-read";
    public const string Fail = "documentation-fail";
}

/// <summary>Checks a documentation folder out, reads it and sends it, on the module fleet's check queue.</summary>
/// <remarks>
/// <b>Never fails the read for the source's sake.</b> A ref that is not there, a folder that is not, a credential the
/// host refuses, a folder over a limit: each is the read's answer, recorded as its failure. Only a failure to reach the
/// Orchestrator escapes, for the activity's retry; so does cancellation. A retry sends every file again, which replaces
/// what the first sent.
/// </remarks>
internal sealed class DocumentationActivities(
    IOrchestratorInternalClient orchestrator,
    ArtifactAccess artifacts,
    ILogger<DocumentationActivities> logger)
{
    private const string Reason = "documentation";

    /// <summary>How many bytes of files one request carries, before base64. An image over it goes alone.</summary>
    internal const long BatchBytes = 4 * 1024 * 1024;

    [Activity(DocumentationActivityNames.Read)]
    public async Task ReadAsync(ReadDocumentationRequest request)
    {
        var ct = ActivityExecutionContext.Current.CancellationToken;

        if (await DocumentationReads.FindAsync(orchestrator, request, ct) is not { } read)
            return;

        var directory = Probes.ScratchDirectory();

        try
        {
            var coordinate = new ArtifactCoordinate(
                "Git", read.Repository, null, read.Ref, null, read.Folder.Length == 0 ? null : read.Folder,
                Documentation: new DocumentationReadKey(read.DocumentationId, read.ReadId));

            FetchedArtifact fetched;

            try
            {
                fetched = await artifacts.FetchAsync(coordinate, directory, Reason, ct);
            }
            catch (Exception error) when (!ct.IsCancellationRequested && error is not GraphQLClientException)
            {
                logger.LogInformation("Could not check out {Repository} at {Ref}: {Error}", read.Repository, read.Ref, error.Message);
                await DocumentationReads.FailAsync(orchestrator, read, error.Message, ct);
                return;
            }

            var limits = new DocumentationReadLimits(read.MaxPages, read.MaxPageBytes, read.MaxImageBytes, read.MaxSnapshotBytes);
            var (files, refused) = DocumentationFolder.Read(fetched.ModuleDirectory, read.Folder, limits);

            if (refused is not null)
            {
                await DocumentationReads.FailAsync(orchestrator, read, refused, ct);
                return;
            }

            foreach (var batch in Batches(files))
            {
                List<DocumentationFileContentInput> contents = [];

                foreach (var file in batch)
                {
                    contents.Add(new DocumentationFileContentInput
                    {
                        Index = file.Index,
                        Content = Convert.ToBase64String(await File.ReadAllBytesAsync(file.FullPath, ct))
                    });
                }

                var staged = await orchestrator.StageDocumentationFiles.ExecuteAsync(
                    new StageDocumentationFilesInput { DocumentationId = read.DocumentationId, ReadId = read.ReadId, Files = contents },
                    ct);

                staged.EnsureNoErrors(data => data.StageDocumentationFiles);
            }

            var recorded = await orchestrator.RecordDocumentationRead.ExecuteAsync(
                new RecordDocumentationReadInput
                {
                    DocumentationId = read.DocumentationId,
                    ReadId = read.ReadId,
                    ReadFrom = DocumentationReads.SourceOf(read),
                    Commit = fetched.ResolvedDigest,
                    Files =
                    [
                        .. files.Select(file => new DocumentationFileInput
                        {
                            Index = file.Index, Path = file.Path, Title = file.Title, Bytes = file.Bytes
                        })
                    ]
                },
                ct);

            recorded.EnsureNoErrors(data => data.RecordDocumentationRead);

            logger.LogInformation(
                "Read {Files} files of {Repository} at {Commit}.", files.Count, read.Repository, fetched.ResolvedDigest);
        }
        finally
        {
            Probes.Remove(directory);
        }
    }

    /// <summary>The files in batches of up to <see cref="BatchBytes"/>, each with at least one file.</summary>
    internal static IEnumerable<IReadOnlyList<DocumentationFileFound>> Batches(IReadOnlyList<DocumentationFileFound> files)
    {
        List<DocumentationFileFound> batch = [];
        long bytes = 0;

        foreach (var file in files)
        {
            if (batch.Count > 0 && bytes + file.Bytes > BatchBytes)
            {
                yield return batch;
                batch = [];
                bytes = 0;
            }

            batch.Add(file);
            bytes += file.Bytes;
        }

        if (batch.Count > 0)
            yield return batch;
    }
}

/// <summary>Ends a read that its activity could not finish, on the tool-neutral queue.</summary>
internal sealed class DocumentationEndings(IOrchestratorInternalClient orchestrator)
{
    [Activity(DocumentationActivityNames.Fail)]
    public async Task FailAsync(ReadDocumentationRequest request, string error)
    {
        var ct = ActivityExecutionContext.Current.CancellationToken;

        if (await DocumentationReads.FindAsync(orchestrator, request, ct) is { } read)
            await DocumentationReads.FailAsync(orchestrator, read, $"The read could not finish: {error}", ct);
    }
}

internal static class DocumentationReads
{
    /// <summary>What the read checks out; null once it is not the read running.</summary>
    public static async Task<IGetDocumentationRead_DocumentationRead?> FindAsync(
        IOrchestratorInternalClient orchestrator,
        ReadDocumentationRequest request,
        CancellationToken ct)
    {
        var found = await orchestrator.GetDocumentationRead.ExecuteAsync(request.DocumentationId, request.ReadId, ct);
        found.EnsureNoErrors();
        return found.Data?.DocumentationRead;
    }

    public static async Task FailAsync(
        IOrchestratorInternalClient orchestrator,
        IGetDocumentationRead_DocumentationRead read,
        string failure,
        CancellationToken ct)
    {
        var recorded = await orchestrator.RecordDocumentationRead.ExecuteAsync(
            new RecordDocumentationReadInput
            {
                DocumentationId = read.DocumentationId,
                ReadId = read.ReadId,
                ReadFrom = SourceOf(read),
                Failure = failure
            },
            ct);

        recorded.EnsureNoErrors(data => data.RecordDocumentationRead);
    }

    public static DocumentationSourceInput SourceOf(IGetDocumentationRead_DocumentationRead read) =>
        new() { Repository = read.Repository, Ref = read.Ref, Folder = read.Folder };
}
