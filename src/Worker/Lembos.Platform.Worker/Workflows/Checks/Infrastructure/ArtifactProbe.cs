using Lembos.Core.Infrastructure;
using Lembos.Platform.Worker.Tools.Execution;
using Lembos.Platform.Worker.Tools.Execution.Artifacts;
using LibGit2Sharp;
using StrawberryShake;

namespace Lembos.Platform.Worker.Workflows.Checks.Infrastructure;

/// <summary>What a check or an inspect's fetch found about one artifact, as a blueprint version records it.</summary>
/// <param name="ResolvedDigest">What the reference resolved to; null where it did not resolve.</param>
public sealed record ArtifactProbeResult(BlueprintVersionAvailability Status, string? Message, string? ResolvedDigest);

/// <summary>
/// Finds out whether a tool step could fetch an artifact, with the same credential, transport and checks of the
/// reference, digest and path, and downloads as little as it can. <see cref="FetchAsync"/> fetches it whole instead.
/// </summary>
/// <remarks>
/// Only a version with a path inside the artifact has its content fetched, because a missing module directory would
/// pass the reference listing and fail every tool step (ADR018). A source that is missing or will not open is a
/// result, never a failure of the work that asked.
/// </remarks>
internal sealed class ArtifactProbe(ArtifactAccess access, ArtifactFetcher fetcher, ConnectionObserver observer)
{
    public async Task<ArtifactProbeResult> ProbeAsync(
        ArtifactCoordinate coordinate,
        string reason,
        CancellationToken ct)
    {
        var directory = Probes.ScratchDirectory();

        try
        {
            var (found, _) = await AttemptAsync(coordinate, reason,
                (presenting, presented) => fetcher.InspectAsync(coordinate, directory, presenting, ct, presented), ct);
            return found;
        }
        finally
        {
            Probes.Remove(directory);
        }
    }

    /// <summary>
    /// Fetches the artifact whole into <paramref name="intoDirectory"/>, which the caller removes. <c>Fetched</c> holds
    /// the module's directory, and is null when the artifact was not fetched.
    /// </summary>
    public Task<(ArtifactProbeResult Found, FetchedArtifact? Fetched)> FetchAsync(
        ArtifactCoordinate coordinate,
        string intoDirectory,
        string reason,
        CancellationToken ct) =>
        AttemptAsync(coordinate, reason,
            (presenting, presented) => fetcher.FetchAsync(coordinate, intoDirectory, presenting, ct, presented), ct);

    private async Task<(ArtifactProbeResult, FetchedArtifact?)> AttemptAsync(
        ArtifactCoordinate coordinate,
        string reason,
        Func<ArtifactCredential?, Action, Task<FetchedArtifact>> fetch,
        CancellationToken ct)
    {
        IssuedAccess? issued;

        try
        {
            issued = await access.IssueAsync(coordinate, reason, ct);
        }
        catch (GraphQLClientException refused)
        {
            // The Orchestrator could not issue the credential that covers this source — a GitHub App not installed
            // for the owner, GitHub refusing the app. That is the answer: a tool step would stop at the same place.
            return (new ArtifactProbeResult(
                BlueprintVersionAvailability.Unauthorized,
                $"The credential for {coordinate.Location} could not be issued: {refused.Message}",
                null), null);
        }

        var credential = issued?.Credential;

        try
        {
            // Through the observer, so a check that presented a credential answers for the credential too.
            var fetched = await observer.ObserveCredentialAsync(issued, coordinate.Location, reason, fetch, ct);
            return (new ArtifactProbeResult(BlueprintVersionAvailability.Available, null, fetched.ResolvedDigest), fetched);
        }
        catch (ArtifactFetchException error)
        {
            return (new ArtifactProbeResult(
                error.Failure == ArtifactFetchFailure.DigestMismatch
                    ? BlueprintVersionAvailability.DigestMismatch
                    : BlueprintVersionAvailability.NotFound,
                error.Message,
                error.ResolvedDigest), null);
        }
        catch (Exception error) when (error is LibGit2SharpException or InvalidOperationException)
        {
            return (Classify(error.Message, coordinate.Location, credential), null);
        }
        catch (HttpRequestException error) when (!ct.IsCancellationRequested)
        {
            // A registry that never answered — no such host, a refused connection. One that answered is an
            // InvalidOperationException above, with its status in the message.
            return (new ArtifactProbeResult(
                BlueprintVersionAvailability.Unreachable, $"{coordinate.Location} did not answer: {error.Message}", null), null);
        }
    }

    /// <summary>Sorts a transport failure into what the platform records.</summary>
    /// <remarks>
    /// By message, because libgit2 reports every transport failure as one exception type. Anything not recognised is
    /// recorded as an error with the message intact, so a misreading costs a vaguer status, never a lost reason.
    /// <para>
    /// A host that hides private repositories answers "authentication required" for one that does not exist too. So an
    /// anonymous refusal is reported as either, with the fix for each.
    /// </para>
    /// </remarks>
    internal static ArtifactProbeResult Classify(string message, string location, ArtifactCredential? credential)
    {
        var text = message.ToLowerInvariant();

        if (text.Contains("host key mismatch") || text.Contains("private key could not be read"))
            return new ArtifactProbeResult(BlueprintVersionAvailability.Error, message, null);

        if (text.Contains("authentication") || text.Contains("no callback set") || text.Contains("401")
            || text.Contains("403") || text.Contains("credentials"))
        {
            return new ArtifactProbeResult(
                BlueprintVersionAvailability.Unauthorized,
                credential is null
                    ? $"{location} asked for credentials and none match it. If it is private, give a credential "
                      + "a prefix that covers it; if it is public, check that it exists."
                    : $"{location} refused the credential: {message}",
                null);
        }

        if (text.Contains("404") || text.Contains("not found"))
            return new ArtifactProbeResult(BlueprintVersionAvailability.NotFound, $"{location} does not exist: {message}", null);

        if (text.Contains("resolve") || text.Contains("connect") || text.Contains("timed out") || text.Contains("timeout"))
            return new ArtifactProbeResult(BlueprintVersionAvailability.Unreachable, $"{location} did not answer: {message}", null);

        return new ArtifactProbeResult(BlueprintVersionAvailability.Error, message, null);
    }
}
