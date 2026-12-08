using System.Text.RegularExpressions;
using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Hosting;
using Lembos.Platform.Worker.Tools.Execution.Artifacts;
using StrawberryShake;
using VerificationStatus = Lembos.Core.Infrastructure.VerificationStatus;

namespace Lembos.Platform.Worker.Tools.Execution;

/// <summary>
/// Records what real work found about a connection — a tool step reaching its execution target, a fetch presenting
/// a credential — onto the thing it used, as a connection check would (ADR018).
/// </summary>
/// <remarks>
/// <b>Every use is a check that nobody had to ask for.</b> A check runs when something changes. The work runs every
/// day. When a role's trust policy is edited upstream, or a token is revoked, the first step after that finds it. It is
/// recorded here, on the target's or the credential's own page, and not only in that step's failure.
/// <para>
/// <b>Only what the work proves.</b> Success is recorded only where the work actually used the connection — a
/// credential that the host never asked for says nothing about the credential. A failure is recorded only when it is
/// clearly the connection's: a refused credential, an unreachable host, a certificate that does not match. A step that
/// fails on its own configuration says nothing about the connection, and leaves its status alone.
/// </para>
/// <para>
/// <b>Recording never fails the work.</b> Recording is best effort. A failure to record is logged, and the step or
/// fetch goes on with its own outcome.
/// </para>
/// </remarks>
internal sealed class ConnectionObserver(IOrchestratorInternalClient orchestrator, ILogger<ConnectionObserver> logger)
{
    /// <summary>
    /// Runs work that reaches an execution target, and records on the target what it found.
    /// </summary>
    /// <param name="reached">
    /// Whether the work's outcome proves that the target was reached. Not every pass touches the target.
    /// </param>
    /// <param name="reason">
    /// What used the target, as the message writes it, for example <c>instance step group 0192…</c>.
    /// </param>
    public async Task<T> ObserveTargetAsync<T>(
        Guid targetId,
        string reason,
        Func<Task<T>> work,
        Func<T, bool> reached,
        CancellationToken ct)
    {
        T result;

        try
        {
            result = await work();
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            if (ConnectionFailures.OfTarget(Describe(error)) is { } failure)
                await RecordTargetAsync(targetId, failure.Status, $"{reason} could not use it: {failure.Evidence}", ct);

            throw;
        }

        if (reached(result))
            await RecordTargetAsync(targetId, VerificationStatus.Reachable, $"Reached by {reason}.", ct);

        return result;
    }

    /// <summary>
    /// Runs a fetch that may present a credential, and records on the credential what it found.
    /// </summary>
    /// <param name="fetch">
    /// Takes the credential, and a callback that the transport calls when it presents the credential.
    /// </param>
    public async Task<T> ObserveCredentialAsync<T>(
        IssuedAccess? issued,
        string address,
        string reason,
        Func<ArtifactCredential?, Action, Task<T>> fetch,
        CancellationToken ct)
    {
        var presented = false;
        T result;

        try
        {
            result = await fetch(issued?.Credential, () => presented = true);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            if (issued is not null && presented && ConnectionFailures.OfCredential(Describe(error)) is { } failure)
            {
                await RecordCredentialAsync(
                    issued, failure.Status, $"Refused fetching {address} for {reason}: {failure.Evidence}", ct);
            }

            throw;
        }

        if (issued is not null && presented)
        {
            await RecordCredentialAsync(
                issued, VerificationStatus.Reachable, $"Accepted fetching {address} for {reason}.", ct);
        }

        return result;
    }

    private Task RecordTargetAsync(Guid id, VerificationStatus status, string message, CancellationToken ct) =>
        RecordAsync(
            "execution target", id,
            async () => (await orchestrator.RecordExecutionTargetVerification.ExecuteAsync(
                new RecordExecutionTargetVerificationInput { Id = id, Status = status.ToString(), Message = message },
                ct)).EnsureNoErrors(data => data.RecordExecutionTargetVerification));

    private Task RecordCredentialAsync(IssuedAccess issued, VerificationStatus status, string message, CancellationToken ct) =>
        RecordAsync(
            "credential", issued.CredentialId,
            async () => (await orchestrator.RecordCredentialVerification.ExecuteAsync(
                new RecordCredentialVerificationInput
                {
                    Id = issued.CredentialId,
                    Purpose = issued.Purpose,
                    SourceType = issued.SourceType,
                    Status = status.ToString(),
                    Message = message
                },
                ct)).EnsureNoErrors(data => data.RecordCredentialVerification));

    private async Task RecordAsync(string what, Guid id, Func<Task> record)
    {
        try
        {
            await record();
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            logger.LogWarning(error, "Could not record what using {What} {Id} found.", what, id);
        }
    }

    /// <summary>
    /// Every message in the chain of inner exceptions, because a tool's transcript is usually in an inner exception.
    /// </summary>
    private static string Describe(Exception error)
    {
        var messages = new List<string>();

        for (var current = error; current is not null; current = current.InnerException)
            messages.Add(current.Message);

        return string.Join('\n', messages);
    }
}

/// <summary>
/// A credential as issued for one fetch: what to present, and which credential and purpose it was issued for.
/// </summary>
internal sealed record IssuedAccess(Guid CredentialId, string Purpose, string? SourceType, ArtifactCredential Credential);

/// <summary>A failure that is clearly about a connection, and the line of output that shows it.</summary>
internal sealed record ConnectionFailure(VerificationStatus Status, string Evidence);

/// <summary>
/// Tells a connection failure apart from every other failure, by what the tool or the transport wrote.
/// </summary>
/// <remarks>
/// It goes by the message, because terraform, helm and libgit2 report every failure as text. Each phrase here is one
/// that the provider or the client library itself writes. A failure that matches none is left alone, not guessed at,
/// because a status set wrongly is worse than one not set.
/// </remarks>
internal static partial class ConnectionFailures
{
    // ── Execution targets: what terraform's providers and helm's Kubernetes client say ──
    //
    // Kept apart from the git phrases below because the artifact is fetched inside the same step that reaches the
    // target, and a repository refusing a token must not be recorded as the cloud account refusing a session.

    private static readonly string[] TargetRefused =
    [
        "InvalidClientTokenId", "SignatureDoesNotMatch", "ExpiredToken", "UnrecognizedClientException",
        "no valid credential sources", "failed to refresh cached credentials", "is not authorized to perform: sts:AssumeRole",
        "the server has asked for the client to provide credentials", "You must be logged in to the server"
    ];

    // Answered, accepted who the platform is, and is not what the connection says: a permission it lacks, a
    // certificate it does not present.
    private static readonly string[] TargetMisconfigured = ["AccessDenied", "is forbidden"];

    private static readonly string[] TargetCertificate = ["x509:", "certificate signed by unknown authority"];

    private static readonly string[] TargetUnreachable = ["Kubernetes cluster unreachable"];

    private static readonly string[] TargetNotAnswering = ["no such host", "connection refused", "i/o timeout", "no route to host"];

    // ── Source access: what libgit2 and the SSH transport say ──

    private static readonly string[] CredentialRefused =
    [
        "too many redirects or authentication replays", "remote authentication required", "SSH authentication failed",
        "authentication required", "status code: 401", "status code: 403"
    ];

    private static readonly string[] CredentialMisconfigured = ["host key mismatch", "private key could not be read"];

    /// <remarks>
    /// A certificate or a host that does not answer is the target's only on a line that is a request to the target's
    /// own API. A module also reaches other hosts: an OIDC issuer for its thumbprint, an HTTP data source, a registry.
    /// Their failures are the step's, and say nothing about the account or the cluster the step ran on.
    /// </remarks>
    public static ConnectionFailure? OfTarget(string text) =>
        Find(text, TargetRefused, VerificationStatus.Unauthorized)
        ?? Find(text, TargetMisconfigured, VerificationStatus.Misconfigured)
        ?? Find(text, TargetCertificate, VerificationStatus.Misconfigured, IsTargetRequest)
        ?? Find(text, TargetUnreachable, VerificationStatus.Unreachable)
        ?? Find(text, TargetNotAnswering, VerificationStatus.Unreachable, IsTargetRequest);

    /// <summary>
    /// Only a refusal is the credential's. A host that did not answer, or a repository not found, says nothing
    /// about the credential presented to it.
    /// </summary>
    public static ConnectionFailure? OfCredential(string text) =>
        Find(text, CredentialRefused, VerificationStatus.Unauthorized)
        ?? Find(text, CredentialMisconfigured, VerificationStatus.Misconfigured);

    private static bool IsTargetRequest(string line) =>
        line.Contains("operation error ", StringComparison.Ordinal) || TargetApiAddress().IsMatch(line);

    // The AWS SDK writes "operation error <Service>: <Operation>" for every call it makes, so its line needs no
    // address. Kubernetes' client and Azure's write the request's address, and the path's first part says which API it
    // is: Kubernetes' own, Resource Manager's subscriptions, or Entra's token endpoint under a tenant.
    [GeneratedRegex("""
        "https?://[^/"\s]+/(?:api|apis|version|openapi|subscriptions|[^/"\s]+/oauth2)[/?"]
        """, RegexOptions.IgnoreCase)]
    private static partial Regex TargetApiAddress();

    private static ConnectionFailure? Find(
        string text, string[] phrases, VerificationStatus status, Func<string, bool>? onLine = null)
    {
        foreach (var line in text.Split('\n'))
        {
            if (phrases.Any(phrase => line.Contains(phrase, StringComparison.OrdinalIgnoreCase))
                && (onLine is null || onLine(line)))
            {
                var evidence = line.Trim();
                return new ConnectionFailure(status, evidence.Length > 400 ? evidence[..400] + "…" : evidence);
            }
        }

        return null;
    }
}
