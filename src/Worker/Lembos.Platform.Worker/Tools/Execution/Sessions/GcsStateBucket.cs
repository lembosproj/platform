using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Lembos.Platform.Worker.Tools.Execution.Sessions;

/// <summary>
/// Where a project keeps its levels' state, and the bucket's name: the project's own name, or the platform's name when
/// the project named none (ADR011).
/// </summary>
/// <remarks>
/// The project always decides the location. The platform's name is fixed per project, so every run finds the bucket
/// that the first run made. Bucket names are global across Cloud Storage, and a name made for each project is one
/// that no other project takes first.
/// </remarks>
/// <param name="EmulatorUrl">An emulator of Google, whose storage is asked instead.</param>
internal sealed record GcsStateBucket(
    string ProjectId,
    string BucketName,
    string Location,
    string UniverseDomain,
    string? EmulatorUrl)
{
    /// <summary>Google's own universe, whose storage the backend reaches with no endpoint of its own.</summary>
    public const string GoogleUniverse = "googleapis.com";

    /// <summary>
    /// The label that a bucket made by the platform carries, so that a person reading the project knows what it is for.
    /// </summary>
    public const string PurposeLabel = "lembos-purpose";
    public const string StatePurpose = "state";

    /// <summary>
    /// What a run must hold on the bucket to keep its state there and lock it: permissions that Storage Object Admin
    /// grants.
    /// </summary>
    public static readonly string[] StatePermissions =
        ["storage.objects.get", "storage.objects.create", "storage.objects.delete", "storage.objects.list"];

    public static GcsStateBucket Of(string projectId, string location, string? bucketName, string universeDomain, string? emulatorUrl) =>
        new(projectId, bucketName ?? NameFor(projectId), location, universeDomain, emulatorUrl);

    /// <summary>31 characters: <c>lembos-tfstate-</c> and the start of the project's digest.</summary>
    public static string NameFor(string projectId) =>
        "lembos-tfstate-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(projectId.ToLowerInvariant())))[..16];

    /// <summary>
    /// The Cloud Storage JSON API, with the ending that the backend's <c>storage_custom_endpoint</c> expects.
    /// </summary>
    public string StorageApi => EmulatorUrl is { } emulator
        ? $"{emulator.TrimEnd('/')}/storage/v1/"
        : $"https://storage.{UniverseDomain}/storage/v1/";

    /// <summary>
    /// What the backend is pointed at: the emulator, or a sovereign universe's storage. Null for Google's own storage,
    /// which the backend finds itself.
    /// </summary>
    public string? CustomEndpoint => EmulatorUrl is null && UniverseDomain == GoogleUniverse ? null : StorageApi;

    public override string ToString() => $"gs://{BucketName}";
}

/// <summary>What Cloud Storage answered: its status, and its error message, if any.</summary>
internal sealed record GcsAnswer(HttpStatusCode Status, string Body)
{
    public bool Succeeded => (int)Status is >= 200 and < 300;

    /// <summary>
    /// Google's error message after a colon. The message names the cause and carries no secret. When Google gave no
    /// message, the status code in brackets.
    /// </summary>
    public string Said => Message is { } message ? $": {message}" : $" ({(int)Status})";

    private string? Message
    {
        get
        {
            try
            {
                using var read = JsonDocument.Parse(Body);
                return read.RootElement.TryGetProperty("error", out var error)
                       && error.ValueKind == JsonValueKind.Object
                       && error.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String
                    ? message.GetString()
                    : null;
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }
}

/// <summary>
/// The few Cloud Storage calls that state needs, signed in with one token: read the bucket, make it, and ask what the
/// token may do there.
/// </summary>
internal sealed class GcsStateBucketApi(HttpClient client, string token, GcsStateBucket bucket)
{
    public GcsStateBucket Bucket { get; } = bucket;

    public Task<GcsAnswer> ReadBucketAsync(CancellationToken ct) =>
        SendAsync(new HttpRequestMessage(HttpMethod.Get, $"{Bucket.StorageApi}b/{Uri.EscapeDataString(Bucket.BucketName)}"), ct);

    /// <summary>
    /// Makes the bucket in its location. The bucket keeps every version of an object. Its access is decided by roles
    /// alone and is never public, and it is labelled for what it is for.
    /// </summary>
    public Task<GcsAnswer> MakeBucketAsync(CancellationToken ct) =>
        SendAsync(
            new HttpRequestMessage(HttpMethod.Post, $"{Bucket.StorageApi}b?project={Uri.EscapeDataString(Bucket.ProjectId)}")
            {
                Content = JsonContent.Create(new
                {
                    name = Bucket.BucketName,
                    location = Bucket.Location,
                    versioning = new { enabled = true },
                    iamConfiguration = new
                    {
                        uniformBucketLevelAccess = new { enabled = true },
                        publicAccessPrevention = "enforced"
                    },
                    labels = new Dictionary<string, string> { [GcsStateBucket.PurposeLabel] = GcsStateBucket.StatePurpose }
                })
            },
            ct);

    /// <summary>
    /// Which of <see cref="GcsStateBucket.StatePermissions"/> the token does not hold on the bucket. The question is
    /// asked of the bucket, which answers anybody who may see it, so nothing beyond reading the bucket is needed to
    /// ask. Null when the bucket would not say.
    /// </summary>
    public async Task<(GcsAnswer Answer, IReadOnlyList<string>? Missing)> MissingPermissionsAsync(CancellationToken ct)
    {
        var asked = string.Join('&', GcsStateBucket.StatePermissions.Select(permission => $"permissions={permission}"));
        var answer = await SendAsync(
            new HttpRequestMessage(
                HttpMethod.Get, $"{Bucket.StorageApi}b/{Uri.EscapeDataString(Bucket.BucketName)}/iam/testPermissions?{asked}"),
            ct);

        if (!answer.Succeeded)
            return (answer, null);

        using var read = JsonDocument.Parse(answer.Body);
        var held = read.RootElement.TryGetProperty("permissions", out var permissions) && permissions.ValueKind == JsonValueKind.Array
            ? permissions.EnumerateArray().Select(permission => permission.GetString()).ToHashSet(StringComparer.Ordinal)
            : [];

        return (answer, [.. GcsStateBucket.StatePermissions.Where(permission => !held.Contains(permission))]);
    }

    private async Task<GcsAnswer> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using (request)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            using var response = await client.SendAsync(request, ct);
            return new GcsAnswer(response.StatusCode, await response.Content.ReadAsStringAsync(ct));
        }
    }
}
