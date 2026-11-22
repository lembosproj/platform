using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using Amazon.Runtime;
using Amazon.SecurityToken;
using Amazon.SecurityToken.Model;
using k8s;
using k8s.Autorest;
using k8s.Models;
using Lembos.Core.Infrastructure;
using Lembos.Platform.Worker.Tools.Execution;
using Lembos.Platform.Worker.Tools.Execution.Sessions;
using Lembos.Platform.Worker.Tools.Helm.Infrastructure;

namespace Lembos.Platform.Worker.Workflows.Checks.Infrastructure;

/// <summary>What a probe found, in the vocabulary the target records it in.</summary>
/// <param name="AuthenticatedAs">Who the subject said the credential is, when it accepted it.</param>
/// <param name="ExpiresAt">When the issuer says the credential stops being accepted, where it said.</param>
public sealed record ProbeResult(
    VerificationStatus Status,
    string Message,
    string? AuthenticatedAs = null,
    DateTimeOffset? ExpiresAt = null);

/// <summary>Asks an AWS account who the platform is, and compares it with the account the target names.</summary>
/// <remarks>
/// <c>GetCallerIdentity</c> is the one call every principal may make whatever its policies. So it separates a
/// credential that does not work from one that works and is not allowed something, which is a tool step's problem.
/// </remarks>
internal static class AwsTargetProbe
{
    /// <remarks>
    /// STS is asked in the session's region, because GovCloud and China are not reached through the commercial
    /// partition. An emulator ignores the region.
    /// </remarks>
    public static async Task<ProbeResult> ProbeAsync(AwsSession session, string? accountId, CancellationToken ct)
    {
        var emulatorUrl = session.EmulatorUrl;

        try
        {
            var config = new AmazonSecurityTokenServiceConfig();
            AwsClients.Point(config, emulatorUrl, session.DefaultRegion ?? AwsClients.CommercialRegion);

            using var sts = new AmazonSecurityTokenServiceClient(AwsClients.Credentials(session), config);
            var identity = await sts.GetCallerIdentityAsync(new GetCallerIdentityRequest(), ct);

            // The whole reason the account id is recorded: an assumed role resolves to exactly one account, and
            // finding out it is not the one named is the difference between provisioning into production and
            // discovering afterwards that it went somewhere else.
            //
            // Not compared against an emulator, which answers with one fixed account whatever key it is handed —
            // so the comparison would fail every emulated target and prove nothing about any of them.
            if (emulatorUrl is null
                && accountId is { Length: > 0 } expected
                && !string.Equals(identity.Account, expected, StringComparison.Ordinal))
            {
                return new ProbeResult(
                    VerificationStatus.Misconfigured,
                    $"The credential authenticates in account {identity.Account}, but this target names {expected}. "
                    + "Work here would provision into the wrong account.");
            }

            return new ProbeResult(VerificationStatus.Reachable, $"Authenticated as {identity.Arn}.", identity.Arn);
        }
        catch (AmazonServiceException error) when (error.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized
            || error.ErrorCode is "InvalidClientTokenId" or "SignatureDoesNotMatch" or "ExpiredToken" or "AccessDenied")
        {
            return new ProbeResult(VerificationStatus.Unauthorized, $"AWS refused the credential: {error.Message}");
        }
        catch (Exception error) when (Probes.IsUnreachable(error, ct))
        {
            return new ProbeResult(VerificationStatus.Unreachable, $"AWS did not answer: {Probes.Innermost(error)}");
        }
        catch (AmazonClientException error)
        {
            // Raised before any call is made — typically an ambient session on a worker that has no identity of
            // its own to fall back to.
            return new ProbeResult(VerificationStatus.Misconfigured, $"No usable AWS credential: {error.Message}");
        }
    }
}

/// <summary>Asks a cluster what version it runs, then whether the platform may do what Helm needs (ADR018).</summary>
/// <remarks>
/// Two calls, because they fail for different reasons. The version call proves the server answers with the certificate
/// the connection trusts. The access review proves the identity is accepted and may create secrets in the namespace.
/// </remarks>
internal static class KubernetesTargetProbe
{
    public static async Task<ProbeResult> ProbeAsync(IssuedSession session, CancellationToken ct)
    {
        var directory = Probes.ScratchDirectory();

        try
        {
            // The same kubeconfig a rollout would write, so a check cannot pass on a credential shape helm would
            // be refused.
            IReadOnlyDictionary<string, string> environment;

            try
            {
                environment = KubeSession.Write(directory, session);
            }
            catch (InvalidOperationException error)
            {
                return new ProbeResult(VerificationStatus.Misconfigured, error.Message);
            }

            var config = KubernetesClientConfiguration.BuildConfigFromConfigFile(environment["KUBECONFIG"]);
            using var client = new Kubernetes(config);

            var version = await client.Version.GetCodeAsync(ct);
            var ns = (session as KubeApiSession)?.Namespace ?? "default";

            var review = await client.AuthorizationV1.CreateSelfSubjectAccessReviewAsync(
                new V1SelfSubjectAccessReview
                {
                    Spec = new V1SelfSubjectAccessReviewSpec
                    {
                        ResourceAttributes = new V1ResourceAttributes
                        {
                            Verb = "create",
                            Resource = "secrets",
                            NamespaceProperty = ns
                        }
                    }
                },
                cancellationToken: ct);

            if (review.Status?.Allowed != true)
            {
                return new ProbeResult(
                    VerificationStatus.Misconfigured,
                    $"Kubernetes {version.GitVersion} accepted the credential, but it may not create secrets in "
                    + $"'{ns}'. Helm records every release as one, so a rollout here would fail.");
            }

            return new ProbeResult(
                VerificationStatus.Reachable, $"Kubernetes {version.GitVersion}; may install into '{ns}'.");
        }
        catch (HttpOperationException error) when (error.Response.StatusCode is HttpStatusCode.Unauthorized
            or HttpStatusCode.Forbidden)
        {
            return new ProbeResult(
                VerificationStatus.Unauthorized,
                $"The cluster refused the credential ({(int)error.Response.StatusCode}).");
        }
        catch (Exception error) when (Probes.Find<AuthenticationException>(error) is { } tls)
        {
            // Answered, and not with the certificate the connection says to trust — a wrong CA, or the wrong server.
            return new ProbeResult(
                VerificationStatus.Misconfigured,
                $"The server's certificate is not the one this target trusts: {tls.Message}");
        }
        catch (Exception error) when (Probes.IsUnreachable(error, ct))
        {
            return new ProbeResult(VerificationStatus.Unreachable, $"The cluster did not answer: {Probes.Innermost(error)}");
        }
        finally
        {
            Probes.Remove(directory);
        }
    }
}

/// <summary>
/// Asks a cluster who a credential is. The version call proves the server answers with a trusted certificate. Every
/// authenticated identity may make the self-subject review, so a refusal is the credential's, not a missing permission
/// (ADR018).
/// </summary>
internal static class KubernetesIdentityProbe
{
    public static async Task<ProbeResult> ProbeAsync(IssuedSession session, CancellationToken ct)
    {
        var directory = Probes.ScratchDirectory();

        try
        {
            IReadOnlyDictionary<string, string> environment;

            try
            {
                environment = KubeSession.Write(directory, session);
            }
            catch (InvalidOperationException error)
            {
                return new ProbeResult(VerificationStatus.Misconfigured, error.Message);
            }

            var config = KubernetesClientConfiguration.BuildConfigFromConfigFile(environment["KUBECONFIG"]);
            using var client = new Kubernetes(config);

            var version = await client.Version.GetCodeAsync(ct);
            var review = await client.AuthenticationV1.CreateSelfSubjectReviewAsync(
                new V1SelfSubjectReview(), cancellationToken: ct);
            var who = review.Status?.UserInfo?.Username;

            return new ProbeResult(
                VerificationStatus.Reachable,
                $"Kubernetes {version.GitVersion} accepted it{(who is null ? "" : $" as {who}")}.",
                who);
        }
        catch (HttpOperationException error) when (error.Response.StatusCode is HttpStatusCode.Unauthorized
            or HttpStatusCode.Forbidden)
        {
            return new ProbeResult(
                VerificationStatus.Unauthorized,
                $"The cluster refused the credential ({(int)error.Response.StatusCode}).");
        }
        catch (Exception error) when (Probes.Find<AuthenticationException>(error) is { } tls)
        {
            return new ProbeResult(
                VerificationStatus.Misconfigured,
                $"The server's certificate is not one this credential's cluster trusts: {tls.Message}");
        }
        catch (Exception error) when (Probes.IsUnreachable(error, ct))
        {
            return new ProbeResult(VerificationStatus.Unreachable, $"The cluster did not answer: {Probes.Innermost(error)}");
        }
        finally
        {
            Probes.Remove(directory);
        }
    }
}

/// <summary>What every probe needs: a place to put files, and a way to tell "nothing answered" apart.</summary>
internal static class Probes
{
    /// <summary>Well past a check activity's ten-minute limit, so a scratch directory this old is a crash's.</summary>
    private static readonly TimeSpan Abandoned = TimeSpan.FromHours(1);

    public static string ScratchDirectory()
    {
        var parent = Path.Combine(Path.GetTempPath(), "lembos-checks");
        WorkDirectories.Sweep(parent, Abandoned, logger: null);

        var directory = Path.Combine(parent, Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(directory);
        return directory;
    }

    public static void Remove(string directory)
    {
        try
        {
            if (System.IO.Directory.Exists(directory))
                System.IO.Directory.Delete(directory, recursive: true);
        }
        catch (IOException)
        {
            // A file still held open by a process that has not yet exited. The directory is under the system's
            // temporary path, and failing the check over the cleanup would record the wrong answer.
        }
    }

    /// <summary>Whether nothing answered — as distinct from something answering no.</summary>
    /// <remarks>A cancellation the activity asked for is not an answer, so it is left to propagate.</remarks>
    public static bool IsUnreachable(Exception error, CancellationToken ct) =>
        !ct.IsCancellationRequested
        && (Find<SocketException>(error) is not null
            || Find<HttpRequestException>(error) is not null
            || Find<TimeoutException>(error) is not null
            || error is TaskCanceledException);

    public static T? Find<T>(Exception error) where T : Exception
    {
        for (var current = error; current is not null; current = current.InnerException)
        {
            if (current is T match)
                return match;
        }

        return null;
    }

    public static string Innermost(Exception error)
    {
        var current = error;

        while (current.InnerException is not null)
            current = current.InnerException;

        return current.Message;
    }
}
