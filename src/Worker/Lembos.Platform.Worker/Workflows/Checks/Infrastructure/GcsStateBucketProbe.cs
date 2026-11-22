using System.Net;
using Lembos.Platform.Worker.Tools.Execution.Sessions;
using VerificationStatus = Lembos.Core.Infrastructure.VerificationStatus;

namespace Lembos.Platform.Worker.Workflows.Checks.Infrastructure;

/// <summary>
/// Asks a project's state bucket what a run may do there, once the project itself was read. It makes nothing (ADR018).
/// </summary>
internal static class GcsStateBucketProbe
{
    public static async Task<ProbeResult> CheckAsync(GcsStateBucketApi api, string who, ProbeResult project, CancellationToken ct)
    {
        var bucket = api.Bucket;
        GcsAnswer read;

        try
        {
            read = await api.ReadBucketAsync(ct);
        }
        catch (HttpRequestException unanswered)
        {
            return new ProbeResult(VerificationStatus.Unreachable, $"Cloud Storage did not answer: {unanswered.Message}");
        }

        if (read.Status == HttpStatusCode.NotFound)
        {
            return new ProbeResult(
                VerificationStatus.Reachable,
                $"{project.Message} Its state bucket {bucket.BucketName} is not there yet; the first run that keeps its state "
                + $"here makes it in {bucket.Location}.");
        }

        if (!read.Succeeded)
            return Refused(read, who, $"read state bucket {bucket}");

        var (asked, missing) = await api.MissingPermissionsAsync(ct);

        if (!asked.Succeeded)
            return Refused(asked, who, $"ask state bucket {bucket} what it may do there");

        return missing is { Count: > 0 }
            ? new ProbeResult(
                VerificationStatus.Unauthorized,
                $"{Capitalized(who)} may not keep state in bucket {bucket}: it lacks {string.Join(", ", missing)}. Give it "
                + $"Storage Object Admin on bucket {bucket.BucketName}.")
            : new ProbeResult(VerificationStatus.Reachable, $"{project.Message} It may keep state in bucket {bucket}.");
    }

    private static ProbeResult Refused(GcsAnswer answer, string who, string what) =>
        answer.Status is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized
            ? new ProbeResult(
                VerificationStatus.Unauthorized,
                $"{Capitalized(who)} may not {what}{answer.Said}. Give it Storage Object Admin on the bucket.")
            : new ProbeResult(VerificationStatus.Misconfigured, $"Cloud Storage answered {(int)answer.Status}{answer.Said} when asked to {what}.");

    private static string Capitalized(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
}
