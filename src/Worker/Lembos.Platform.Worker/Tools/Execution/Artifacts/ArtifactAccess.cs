using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Hosting;
using StrawberryShake;

namespace Lembos.Platform.Worker.Tools.Execution.Artifacts;

/// <summary>
/// Fetches a blueprint version's artifact with whatever credential the Orchestrator says opens it, and records on that
/// credential what the fetch found.
/// </summary>
/// <remarks>
/// The credential is asked for on every fetch rather than cached. So a rotated token takes effect on the next step
/// without a worker restart, and every use of it leaves an audit row naming the source it was for. Every use also
/// reports on the credential: a fetch that presented it says whether the host accepted it (ADR018).
/// <para>
/// Scoped, like the activities that use it, because it holds the orchestrator client, whose lifetime is the
/// activity's.
/// </para>
/// </remarks>
internal sealed class ArtifactAccess(
    IOrchestratorInternalClient orchestrator,
    ArtifactFetcher fetcher,
    ConnectionObserver observer)
{
    /// <param name="reason">Why it is being fetched — a tool step, a check — written into the audit row.</param>
    public async Task<FetchedArtifact> FetchAsync(
        ArtifactCoordinate coordinate,
        string intoDirectory,
        string reason,
        CancellationToken ct)
    {
        var issued = await IssueAsync(coordinate, reason, ct);

        return await observer.ObserveCredentialAsync(
            issued, coordinate.Location, reason,
            (credential, presented) => fetcher.FetchAsync(coordinate, intoDirectory, credential, ct, presented),
            ct);
    }

    /// <summary>
    /// What the coordinate is fetched with, or null to fetch it anonymously. Null is also the answer for a coordinate
    /// that names neither a version nor a documentation read, because a credential is only ever issued against one.
    /// </summary>
    public async Task<IssuedAccess?> IssueAsync(
        ArtifactCoordinate coordinate,
        string reason,
        CancellationToken ct)
    {
        if (coordinate.Documentation is { } documentation)
            return await IssueForDocumentationAsync(documentation, reason, ct);

        if (coordinate.BlueprintVersionId is not { } versionId)
            return null;

        var issued = await orchestrator.IssueSourceCredential.ExecuteAsync(
            new IssueSourceCredentialInput
            {
                BlueprintVersionId = versionId,
                SlotLevel = coordinate.SlotLevel,
                Candidate = coordinate.Candidate,
                Reason = reason
            },
            ct);

        issued.EnsureNoErrors(data => data.IssueSourceCredential);

        return issued.Data?.IssueSourceCredential.CredentialAccess is { } access && ToCredential(access) is { } credential
            ? new IssuedAccess(access.CredentialId, access.Purpose, SourceTypeOf(access), credential)
            : null;
    }

    private async Task<IssuedAccess?> IssueForDocumentationAsync(
        DocumentationReadKey documentation,
        string reason,
        CancellationToken ct)
    {
        var issued = await orchestrator.IssueDocumentationCredential.ExecuteAsync(
            new IssueDocumentationCredentialInput
            {
                DocumentationId = documentation.DocumentationId,
                ReadId = documentation.ReadId,
                Reason = reason
            },
            ct);

        issued.EnsureNoErrors(data => data.IssueDocumentationCredential);

        return issued.Data?.IssueDocumentationCredential.CredentialAccess is { } access && ToCredential(access) is { } credential
            ? new IssuedAccess(access.CredentialId, access.Purpose, SourceTypeOf(access), credential)
            : null;
    }

    /// <summary>What a fetch presents, in the shape of the transport the issued access was made for.</summary>
    internal static ArtifactCredential? ToCredential(ICredentialAccessFields access) =>
        access switch
        {
            ISshKeyAccessFields ssh => new SshArtifactCredential(ssh.User, ssh.PrivateKey, ssh.Passphrase, ssh.HostKeyFingerprint),
            ITokenAccessFields token => new HttpsArtifactCredential(token.Username ?? "x-access-token", token.Token),
            _ => null
        };

    /// <summary>The type of source an access opens, for one issued for source access.</summary>
    internal static string? SourceTypeOf(ICredentialAccessFields access) => access switch
    {
        ISshKeyAccessFields ssh => ssh.SourceType,
        ITokenAccessFields token => token.SourceType,
        _ => null
    };
}
