using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Hosting;
using Lembos.Platform.Worker.Tools.Execution;
using Lembos.Platform.Worker.Tools.Execution.Artifacts;
using Lembos.Platform.Worker.Workflows.Checks.Infrastructure;
using StrawberryShake;
using BlueprintVersionAvailability = Lembos.Core.Infrastructure.BlueprintVersionAvailability;

namespace Lembos.Platform.Worker.Workflows.Inspection;

/// <summary>Fetches a draft level's source, reads what it declares, and records it in parts (ADR018).</summary>
/// <remarks>
/// <b>Never fails the inspect.</b> A source that cannot be fetched or read is an answer, sent as the one part, so an
/// author waiting on an import learns why. Only a failure to record the reading with the Orchestrator, or to reach it,
/// escapes, for the activity's retry; so does cancellation.
/// Every part carries the same header, so whichever part arrives first begins the reading.
/// </remarks>
internal sealed class SourceInterfaceReader(
    IOrchestratorInternalClient orchestrator,
    ArtifactProbe artifacts,
    ILogger<SourceInterfaceReader> logger)
{
    private const string Reason = "inspect";

    /// <summary>How many inputs or outputs one part carries.</summary>
    internal const int BatchSize = 50;

    /// <param name="tool">The type of tool the level is applied with, which says how its artifact is read.</param>
    public async Task ReadAsync(
        Guid groupExecutionId,
        ArtifactCoordinate source,
        BlueprintToolType tool,
        CancellationToken ct)
    {
        var directory = Probes.ScratchDirectory();

        try
        {
            var (found, fetched) = await FetchAsync(source, directory, ct);
            var (reading, unreadable) = fetched is null ? default : Read(fetched.ModuleDirectory, tool);

            foreach (var part in Parts(groupExecutionId, source, found, reading, unreadable))
            {
                var recorded = await orchestrator.RecordSourceInterface.ExecuteAsync(part, ct);
                recorded.EnsureNoErrors(data => data.RecordSourceInterface);
            }

            if (reading is not null)
            {
                logger.LogInformation(
                    "Read {Inputs} inputs, {Outputs} outputs and {Providers} providers of {Location} at {Digest}.",
                    reading.Inputs.Count, reading.Outputs.Count, reading.Providers.Count, source.Location, found.ResolvedDigest);
            }
            else
            {
                logger.LogInformation("Read nothing of {Location}: {Status}. {Reason}",
                    source.Location, found.Status, unreadable ?? found.Message);
            }
        }
        finally
        {
            Probes.Remove(directory);
        }
    }

    /// <summary>
    /// The parts a reading is sent in, each with the same header. A source that could not be fetched or read is sent as
    /// one part. Otherwise each part carries a batch of each type of row, and a module that declares none is one part.
    /// </summary>
    /// <param name="reading">What the fetched module declares; null where it was not fetched or not read.</param>
    /// <param name="unreadable">Why the fetched module could not be read.</param>
    internal static IReadOnlyList<RecordSourceInterfaceInput> Parts(
        Guid groupExecutionId,
        ArtifactCoordinate source,
        ArtifactProbeResult found,
        SourceInterfaceReading? reading,
        string? unreadable)
    {
        var readFrom = BlueprintTools.Input(source);

        if (found.Status != BlueprintVersionAvailability.Available || reading is null)
        {
            return
            [
                new RecordSourceInterfaceInput
                {
                    GroupExecutionId = groupExecutionId,
                    ReadFrom = readFrom,
                    FetchStatus = found.Status.ToString(),
                    Digest = found.ResolvedDigest,
                    FetchMessage = found.Message,
                    Unreadable = found.Status == BlueprintVersionAvailability.Available
                        ? unreadable ?? "Nothing was read."
                        : null,
                    Batch = 0,
                    Batches = 1
                }
            ];
        }

        var inputs = reading.Inputs.Select((input, order) => new ObservedInputInput
        {
            Name = input.Name,
            Order = order,
            TypeSchema = input.TypeSchema,
            Required = input.Required,
            Description = input.Description,
            Default = input.Default
        }).Chunk(BatchSize).ToList();

        var outputs = reading.Outputs.Select((output, order) => new ObservedOutputInput
        {
            Name = output.Name,
            Order = order,
            TypeSchema = output.TypeSchema,
            Description = output.Description,
            Sensitive = output.Sensitive
        }).Chunk(BatchSize).ToList();

        // Few, and what the reading needs to begin, so every part carries them all: whichever arrives first begins it.
        List<ObservedProviderInput> providers =
        [
            .. reading.Providers.Select(provider => new ObservedProviderInput
            {
                LocalName = provider.LocalName,
                Source = provider.Source,
                Alias = provider.Alias,
                ConfiguredByModule = provider.ConfiguredByModule
            })
        ];

        var batches = Math.Max(1, Math.Max(inputs.Count, outputs.Count));

        return
        [
            .. Enumerable.Range(0, batches).Select(batch => new RecordSourceInterfaceInput
            {
                GroupExecutionId = groupExecutionId,
                ReadFrom = readFrom,
                FetchStatus = found.Status.ToString(),
                Digest = found.ResolvedDigest,
                PublishesOutputs = reading.PublishesOutputs,
                ExpectedInputs = reading.Inputs.Count,
                ExpectedOutputs = reading.Outputs.Count,
                Providers = providers,
                Batch = batch,
                Batches = batches,
                Inputs = batch < inputs.Count ? inputs[batch] : [],
                Outputs = batch < outputs.Count ? outputs[batch] : []
            })
        ];
    }

    /// <summary>
    /// What fetching the source found, and the fetched artifact. An error the fetch does not classify is recorded as
    /// the answer too.
    /// </summary>
    private async Task<(ArtifactProbeResult Found, FetchedArtifact? Fetched)> FetchAsync(
        ArtifactCoordinate source,
        string directory,
        CancellationToken ct)
    {
        try
        {
            return await artifacts.FetchAsync(source, directory, Reason, ct);
        }
        catch (Exception error) when (!ct.IsCancellationRequested && error is not GraphQLClientException)
        {
            logger.LogWarning(error, "Could not fetch {Location} to read it.", source.Location);
            return (new ArtifactProbeResult(BlueprintVersionAvailability.Error, error.Message, null), null);
        }
    }

    /// <summary>What the fetched module declares, or why it cannot be read; either is the reading's answer.</summary>
    private (SourceInterfaceReading? Reading, string? Unreadable) Read(string moduleDirectory, BlueprintToolType tool)
    {
        try
        {
            return (tool == BlueprintToolType.Helm
                ? HelmInterface.Read(moduleDirectory)
                : TerraformInterface.Read(moduleDirectory, tool), null);
        }
        catch (SourceInterfaceException unreadable)
        {
            return (null, unreadable.Message);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(error, "Could not read {Directory}.", moduleDirectory);
            return (null, $"The fetched module could not be read: {error.Message}");
        }
    }
}
