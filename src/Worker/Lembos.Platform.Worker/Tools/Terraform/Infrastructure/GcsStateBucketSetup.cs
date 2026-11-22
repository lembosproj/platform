using System.Net;
using Lembos.Platform.Worker.Tools.Execution.Sessions;
using Lembos.Platform.Worker.Tools.Terraform.Workflows;

namespace Lembos.Platform.Worker.Tools.Terraform.Infrastructure;

/// <summary>
/// Makes the Cloud Storage bucket that holds a level's state, when it does not exist yet, and makes sure the run may
/// keep state in it. It does for state in Cloud Storage what <see cref="StateBackendBootstrap"/> does for state in S3.
/// </summary>
/// <remarks>
/// <b>Signed in as the run.</b> The run's own account makes everything this class makes. So the roles the run already
/// has decide what it may do here, and nothing is made with more rights than those. No role is given. In Cloud Storage
/// a project's roles reach its buckets, so an account that may make the bucket may also keep state in it. On an
/// operator's own bucket, the operator decides who gets roles.
/// <para>
/// <b>Asked before <c>init</c>.</b> The bucket says which of the object permissions that state needs the run holds. So
/// a run that may not keep state there is refused with the role to give, rather than failing inside the backend.
/// </para>
/// </remarks>
internal sealed class GcsStateBucketSetup(IHttpClientFactory clients, ILogger<GcsStateBucketSetup> logger)
{
    public const string HttpClientName = "gcs-state-bucket";

    public async Task EnsureAsync(GcsStateBackend backend, IssuedSession session, CancellationToken ct)
    {
        var (token, who) = await GcpSignIn.ForAsync(session, ct);

        await EnsureAsync(new GcsStateBucketApi(clients.CreateClient(HttpClientName), token, backend.Bucket), who, ct);
    }

    internal async Task EnsureAsync(GcsStateBucketApi api, string who, CancellationToken ct)
    {
        var bucket = api.Bucket;
        var read = await api.ReadBucketAsync(ct);

        if (read.Status == HttpStatusCode.NotFound)
        {
            logger.LogInformation("Creating state bucket {Bucket} in {Location}", bucket, bucket.Location);
            var made = await api.MakeBucketAsync(ct);

            if (made.Status == HttpStatusCode.Conflict)
            {
                throw new InvalidOperationException(
                    $"The bucket name {bucket.BucketName} is taken in Cloud Storage, by another project{made.Said}. Name "
                    + "another for its state bucket on the project.");
            }

            Require(made, who, $"make bucket {bucket.BucketName} in project {bucket.ProjectId}",
                $"Give it Storage Admin on project {bucket.ProjectId}, or make the bucket and name it on the project.");
        }
        else
        {
            Require(read, who, $"read bucket {bucket}", $"Give it Storage Object Admin on bucket {bucket.BucketName}.");
        }

        var (asked, missing) = await api.MissingPermissionsAsync(ct);

        Require(asked, who, $"ask bucket {bucket} what it may do there", $"Give it Storage Object Admin on bucket {bucket.BucketName}.");

        if (missing is { Count: > 0 })
        {
            throw new InvalidOperationException(
                $"{Capitalized(who)} may not keep state in bucket {bucket}: it lacks {string.Join(", ", missing)}. Give it "
                + $"Storage Object Admin on bucket {bucket.BucketName}.");
        }
    }

    private static void Require(GcsAnswer answer, string who, string what, string remedy)
    {
        if (answer.Succeeded)
            return;

        throw new InvalidOperationException(answer.Status switch
        {
            HttpStatusCode.Unauthorized => $"Google refused {who}'s token{answer.Said}.",
            HttpStatusCode.Forbidden => $"{Capitalized(who)} may not {what}{answer.Said}. {remedy}",
            _ => $"Cloud Storage answered {(int)answer.Status}{answer.Said} when asked to {what}."
        });
    }

    private static string Capitalized(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
}
