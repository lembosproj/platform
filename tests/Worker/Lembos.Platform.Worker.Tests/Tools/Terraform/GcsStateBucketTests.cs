using System.Net;
using System.Text;
using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Tools.Execution.Sessions;
using Lembos.Platform.Worker.Tools.Terraform.Infrastructure;
using Lembos.Platform.Worker.Workflows.Checks.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using VerificationStatus = Lembos.Core.Infrastructure.VerificationStatus;

namespace Lembos.Platform.Worker.Tests.Tools.Terraform;

/// <summary>
/// The bucket a level keeping its state in Cloud Storage keeps it in: made on first use, signed in as the run, and asked
/// before <c>init</c> whether the run may keep state there — by a run and by the project's check alike (ADR011, ADR018).
/// </summary>
[TestClass]
public class GcsStateBucketTests
{
    private const string Who = "the service account deploy@acme-sandbox.iam.gserviceaccount.com";
    private const string Storage = "https://storage.googleapis.com/storage/v1/";

    private static readonly GcsStateBucket Bucket = GcsStateBucket.Of("acme-sandbox", "EU", "acme-tfstate", "googleapis.com", null);

    private const string AllHeld =
        """{"permissions":["storage.objects.get","storage.objects.create","storage.objects.delete","storage.objects.list"]}""";

    /// <summary>Cloud Storage, answering each call by its method and path, the same answer every time.</summary>
    private sealed class CloudStorage(Dictionary<string, (HttpStatusCode Status, string Body)> answers) : HttpMessageHandler
    {
        public List<(string Call, string? Body)> Calls { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var call = $"{request.Method} {request.RequestUri!.GetLeftPart(UriPartial.Path)}";
            Calls.Add((call, request.Content is null ? null : await request.Content.ReadAsStringAsync(ct)));

            var (status, body) = answers.TryGetValue(call, out var answer)
                ? answer
                : throw new AssertFailedException($"Cloud Storage was not expecting {call}.");

            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    private static string Read => $"GET {Storage}b/acme-tfstate";
    private static string Make => $"POST {Storage}b";
    private static string Permissions => $"GET {Storage}b/acme-tfstate/iam/testPermissions";

    private static (GcsStateBucketApi Api, CloudStorage Google) Api(Dictionary<string, (HttpStatusCode, string)> answers)
    {
        var google = new CloudStorage(answers);
        return (new GcsStateBucketApi(new HttpClient(google), "ya29.minted", Bucket), google);
    }

    private static readonly GcsStateBucketSetup Setup = new(new NoClients(), NullLogger<GcsStateBucketSetup>.Instance);

    private sealed class NoClients : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => throw new InvalidOperationException("Each test hands its own client.");
    }

    private static string Error(string message) => $$$"""{"error":{"code":403,"message":"{{{message}}}"}}""";

    // ── The bucket's name and where it is reached ──

    // Why: a project that names only a location still keeps every level's state in one bucket, found again by every run:
    // the platform's name is the project's own, and no other project's. Google's own universe takes no endpoint; an
    // emulator or a sovereign universe is reached at its own storage, or the backend would write to Google.
    [TestMethod]
    public void ABucketLeftUnnamed_IsNamedForItsProject_AndReachedAtItsOwnStorage()
    {
        // When
        var made = GcsStateBucket.Of("Acme-Sandbox", "EU", null, "googleapis.com", null);
        var again = GcsStateBucket.Of("acme-sandbox", "EU", null, "googleapis.com", null);
        var other = GcsStateBucket.Of("acme-prod", "EU", null, "googleapis.com", null);
        var emulated = GcsStateBucket.Of("floci-local", "EU", null, "googleapis.com", "http://floci-gcp.acme.test:4588/");
        var sovereign = GcsStateBucket.Of("acme-sandbox", "EU", "acme-tfstate", "apis-tpczero.goog", null);

        // Then
        Assert.StartsWith("lembos-tfstate-", made.BucketName);
        Assert.AreEqual(31, made.BucketName.Length);
        Assert.AreEqual(again.BucketName, made.BucketName);
        Assert.AreNotEqual(other.BucketName, made.BucketName);
        Assert.IsNull(made.CustomEndpoint);
        Assert.AreEqual("http://floci-gcp.acme.test:4588/storage/v1/", emulated.CustomEndpoint);
        Assert.AreEqual("https://storage.apis-tpczero.goog/storage/v1/", sovereign.CustomEndpoint);
    }

    // ── Before it runs ──

    private static readonly GetInstanceStepGroup_WorkflowAttempt_Executions_Steps_Report_ToolContext_State_GcsState State =
        new(TerraformStateType.Gcs, "gcp", "platform");

    private static GetExecutionTargetForToolWork_ExecutionTarget_GcpProjectTarget Project(string? location) =>
        new(Guid.CreateVersion7(), "platform/gcp-sandbox", "gcp", ExecutionTargetType.GcpProject, ExecutionTargetStatus.Active,
            true, null, "acme-sandbox", "googleapis.com",
            location is null ? null : new GetExecutionTargetForToolWork_ExecutionTarget_GcsStateBucket_GcsStateBucket(location, null));

    // Why: a project has no location of its own, and state holds every attribute of what was built, so where it is kept is
    // chosen, never guessed: with none said, the run is refused before it runs, saying where to say it.
    [TestMethod]
    public void StateInAProjectThatSaysNoLocation_IsRefusedBeforeItRuns()
    {
        Assert.Contains("says no location", ModulePreparer.GcsRefusal(State, Project(null))!);
        Assert.IsNull(ModulePreparer.GcsRefusal(State, Project("EU")));
    }

    // ── Made on first use ──

    // Why: state is the record of what exists, so the bucket keeps every version of it, is reached by roles alone and is
    // never public; made by the run, it is made with nothing the run may not do itself.
    [TestMethod]
    public async Task AMissingBucket_IsMadeVersionedAndPrivate_InItsLocation_AndAskedWhatTheRunMayDo()
    {
        // Given
        var (api, google) = Api(new()
        {
            [Read] = (HttpStatusCode.NotFound, "{}"),
            [Make] = (HttpStatusCode.OK, "{}"),
            [Permissions] = (HttpStatusCode.OK, AllHeld)
        });

        // When
        await Setup.EnsureAsync(api, Who, TestContext.CancellationToken);

        // Then
        var made = google.Calls.Single(call => call.Call == Make).Body!;
        Assert.Contains("\"name\":\"acme-tfstate\"", made);
        Assert.Contains("\"location\":\"EU\"", made);
        Assert.Contains("\"versioning\":{\"enabled\":true}", made);
        Assert.Contains("\"publicAccessPrevention\":\"enforced\"", made);
        Assert.Contains("\"lembos-purpose\":\"state\"", made);
        Assert.AreEqual(Permissions, google.Calls[^1].Call);
    }

    // Why: bucket names are global; one another project took is refused with what to do, not with Google's 409.
    [TestMethod]
    public async Task ABucketNameTakenElsewhere_IsRefused_AskingForAnother()
    {
        var (api, _) = Api(new() { [Read] = (HttpStatusCode.NotFound, "{}"), [Make] = (HttpStatusCode.Conflict, "{}") });

        var refused = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Setup.EnsureAsync(api, Who, TestContext.CancellationToken));

        Assert.Contains("is taken in Cloud Storage", refused.Message);
        Assert.Contains("Name another", refused.Message);
    }

    // Why: a run that may not make the bucket is told the role that would let it, or that the bucket may be made by hand.
    [TestMethod]
    public async Task ARunThatMayNotMakeTheBucket_IsRefused_NamingTheRole()
    {
        var (api, _) = Api(new()
        {
            [Read] = (HttpStatusCode.NotFound, "{}"),
            [Make] = (HttpStatusCode.Forbidden, Error("deploy does not have storage.buckets.create access"))
        });

        var refused = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Setup.EnsureAsync(api, Who, TestContext.CancellationToken));

        Assert.Contains("storage.buckets.create", refused.Message);
        Assert.Contains("Storage Admin on project acme-sandbox", refused.Message);
    }

    // Why: on an operator's own bucket, a run that may not write objects would fail inside the backend at init; asked
    // first, it is refused with what it lacks and the role to give.
    [TestMethod]
    public async Task ARunThatMayNotKeepStateInTheBucket_IsRefusedBeforeInit_NamingWhatItLacks()
    {
        var (api, google) = Api(new()
        {
            [Read] = (HttpStatusCode.OK, "{}"),
            [Permissions] = (HttpStatusCode.OK, """{"permissions":["storage.objects.get","storage.objects.list"]}""")
        });

        var refused = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Setup.EnsureAsync(api, Who, TestContext.CancellationToken));

        Assert.Contains("storage.objects.create, storage.objects.delete", refused.Message);
        Assert.Contains("Storage Object Admin on bucket acme-tfstate", refused.Message);
        Assert.IsFalse(google.Calls.Any(call => call.Call == Make));
    }

    // ── The project's check ──

    // Why: a bucket not there yet is made by the first run, so the project is still reachable, and the check makes nothing.
    [TestMethod]
    public async Task TheCheck_OfABucketNotThereYet_SaysItIsMadeOnFirstUse_AndMakesNothing()
    {
        var (api, google) = Api(new() { [Read] = (HttpStatusCode.NotFound, "{}") });

        var result = await GcsStateBucketProbe.CheckAsync(
            api, Who, new ProbeResult(VerificationStatus.Reachable, "Google let x into the project acme-sandbox."), TestContext.CancellationToken);

        Assert.AreEqual(VerificationStatus.Reachable, result.Status);
        Assert.Contains("the first run that keeps its state here makes it in EU", result.Message);
        Assert.HasCount(1, google.Calls);
    }

    // Why: a run that would fail at init is found by the check first, with the role to give.
    [TestMethod]
    public async Task TheCheck_OfABucketTheRunMayNotKeepStateIn_IsUnauthorized()
    {
        var (api, _) = Api(new()
        {
            [Read] = (HttpStatusCode.OK, "{}"),
            [Permissions] = (HttpStatusCode.OK, """{"permissions":["storage.objects.get"]}""")
        });

        var result = await GcsStateBucketProbe.CheckAsync(
            api, Who, new ProbeResult(VerificationStatus.Reachable, "Google let x into the project acme-sandbox."), TestContext.CancellationToken);

        Assert.AreEqual(VerificationStatus.Unauthorized, result.Status);
        Assert.Contains("Storage Object Admin on bucket acme-tfstate", result.Message);
    }

    [TestMethod]
    public async Task TheCheck_OfABucketTheRunMayKeepStateIn_IsReachable()
    {
        var (api, _) = Api(new() { [Read] = (HttpStatusCode.OK, "{}"), [Permissions] = (HttpStatusCode.OK, AllHeld) });

        var result = await GcsStateBucketProbe.CheckAsync(
            api, Who, new ProbeResult(VerificationStatus.Reachable, "Google let x into the project acme-sandbox."), TestContext.CancellationToken);

        Assert.AreEqual(VerificationStatus.Reachable, result.Status);
        Assert.Contains("It may keep state in bucket gs://acme-tfstate.", result.Message);
    }

    public TestContext TestContext { get; set; } = null!;
}
