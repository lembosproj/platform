using System.Net;
using System.Text;
using System.Text.Json;
using Azure.Core;
using Lembos.Core.Infrastructure;
using Lembos.Platform.Worker.Tools.Execution.Sessions;
using Lembos.Platform.Worker.Tools.Terraform.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lembos.Platform.Worker.Tests.Tools.Terraform;

/// <summary>
/// The storage a level keeping its state in Azure keeps it in: made on first use, signed in as the run, with no key; and
/// the run given the role its backend reads with only where the platform made the storage (ADR011).
/// </summary>
[TestClass]
public class AzureStateStorageSetupTests
{
    private const string Subscription = "8f2c6b1e-3d4a-4f5b-9c7d-1e2f3a4b5c6d";
    private const string PrincipalId = "33333333-3333-3333-3333-333333333333";
    private const string Who = "the service principal x";
    private const string ResourceManager = "https://management.azure.com";
    private const string BlobService = "https://acmetfstate.blob.core.windows.net";

    private static readonly AzureStateStore Store = new(Subscription, "lembos-tfstate", "acmetfstate", "tfstate", "westeurope");

    private const string Made = """{"tags":{"lembos:purpose":"state"},"properties":{"provisioningState":"Succeeded"}}""";
    private const string Theirs = """{"properties":{"provisioningState":"Succeeded"}}""";

    /// <summary>A sign-in whose token names the principal by its object id, as Entra's do.</summary>
    private sealed class SignIn : TokenCredential
    {
        private static readonly string Token =
            $"e30.{Convert.ToBase64String(Encoding.UTF8.GetBytes($$"""{"oid":"{{PrincipalId}}"}""")).TrimEnd('=').Replace('+', '-').Replace('/', '_')}.c2ln";

        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            new(Token, DateTimeOffset.UtcNow.AddHours(1));

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            ValueTask.FromResult(GetToken(requestContext, cancellationToken));
    }

    /// <summary>
    /// Azure, answering each call by its method and path in turn: the last answer for a call is given again once the
    /// earlier ones are used.
    /// </summary>
    private sealed class Azure(Dictionary<string, Queue<(HttpStatusCode, string)>> answers) : HttpMessageHandler
    {
        public List<(string Call, string? Body)> Calls { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var call = $"{request.Method} {request.RequestUri!.GetLeftPart(UriPartial.Path)}";
            Calls.Add((call, request.Content is null ? null : await request.Content.ReadAsStringAsync(ct)));

            var queue = answers.TryGetValue(call, out var found)
                ? found
                : throw new AssertFailedException($"Azure was not expecting {call}.");
            var (status, body) = queue.Count > 1 ? queue.Dequeue() : queue.Peek();

            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    private static string Account => $"{ResourceManager}{Store.AccountPath}";
    private static string Group => $"{ResourceManager}{Store.ResourceGroupPath}";
    private static string ArmContainer => $"{Account}/blobServices/default/containers/tfstate";
    private static string BlobContainer => $"{BlobService}/tfstate";

    private static Queue<(HttpStatusCode, string)> Answers(params (HttpStatusCode, string)[] answers) => new(answers);

    private static (HttpStatusCode, string) Answer(HttpStatusCode status, string body = "{}") => (status, body);

    private static readonly AzureStateStorageSetup Setup =
        new(new NoClients(), NullLogger<AzureStateStorageSetup>.Instance) { PollInterval = TimeSpan.Zero, PollAttempts = 3 };

    private sealed class NoClients : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => throw new InvalidOperationException("Each test hands its own client.");
    }

    private static Task EnsureAsync(Azure azure) =>
        Setup.EnsureAsync(AzureStateStorageApi.For(new HttpClient(azure), new SignIn(), Store, AzureCloud.Public, null), Who, CancellationToken.None);

    // Why: a first run in a subscription finds nothing to keep its state in. Made by the run itself, with no key and
    // nothing public, the storage is reached only as the run reaches it; given the role, its backend reads it.
    [TestMethod]
    public async Task MissingStorage_IsMadeWithNoKey_AndTheRunGivenTheRoleItReadsWith()
    {
        // Given
        var azure = new Azure(new()
        {
            [$"GET {Account}"] = Answers(Answer(HttpStatusCode.NotFound), Answer(HttpStatusCode.OK, Made)),
            [$"GET {Group}"] = Answers(Answer(HttpStatusCode.NotFound)),
            [$"PUT {Group}"] = Answers(Answer(HttpStatusCode.Created)),
            [$"PUT {Account}"] = Answers(Answer(HttpStatusCode.Accepted, string.Empty)),
            [$"PUT {Account}/blobServices/default"] = Answers(Answer(HttpStatusCode.OK)),
            [$"GET {ArmContainer}"] = Answers(Answer(HttpStatusCode.NotFound)),
            [$"PUT {ArmContainer}"] = Answers(Answer(HttpStatusCode.Created)),
            [$"GET {BlobContainer}"] = Answers(Answer(HttpStatusCode.Forbidden), Answer(HttpStatusCode.OK)),
            [$"PUT {Account}/providers/Microsoft.Authorization/roleAssignments/{AzureStateStorageApi.AssignmentName(Store, PrincipalId)}"] = Answers(Answer(HttpStatusCode.Created))
        });

        // When
        await EnsureAsync(azure);

        // Then
        var account = JsonDocument.Parse(azure.Calls.Single(call => call.Call == $"PUT {Account}").Body!).RootElement;
        Assert.IsFalse(account.GetProperty("properties").GetProperty("allowSharedKeyAccess").GetBoolean());
        Assert.IsFalse(account.GetProperty("properties").GetProperty("allowBlobPublicAccess").GetBoolean());
        Assert.AreEqual("westeurope", account.GetProperty("location").GetString());
        Assert.AreEqual("state", account.GetProperty("tags").GetProperty("lembos:purpose").GetString());

        var role = JsonDocument.Parse(azure.Calls.Single(call => call.Call.Contains("roleAssignments")).Body!).RootElement;
        Assert.AreEqual(PrincipalId, role.GetProperty("properties").GetProperty("principalId").GetString());
        StringAssert.EndsWith(role.GetProperty("properties").GetProperty("roleDefinitionId").GetString(), AzureStateStorageApi.BlobDataContributor);

        var versions = JsonDocument.Parse(azure.Calls.Single(call => call.Call.EndsWith("blobServices/default")).Body!).RootElement;
        Assert.IsTrue(versions.GetProperty("properties").GetProperty("isVersioningEnabled").GetBoolean());
    }

    // Why: storage a run already reads is left as it is: a second run changes nothing in the subscription.
    [TestMethod]
    public async Task StorageTheRunReads_IsLeftAsItIs()
    {
        // Given
        var azure = new Azure(new()
        {
            [$"GET {Account}"] = Answers(Answer(HttpStatusCode.OK, Theirs)),
            [$"GET {ArmContainer}"] = Answers(Answer(HttpStatusCode.OK)),
            [$"GET {BlobContainer}"] = Answers(Answer(HttpStatusCode.OK))
        });

        // When
        await EnsureAsync(azure);

        // Then
        Assert.IsTrue(azure.Calls.All(call => call.Call.StartsWith("GET ", StringComparison.Ordinal)));
    }

    // Why: on an operator's own storage, giving roles is the operator's. A run that may not read it is refused before
    // init, saying the role to give, rather than giving itself one there.
    [TestMethod]
    public async Task AnOperatorsStorage_TheRunMayNotRead_IsRefused_NamingTheRole()
    {
        // Given
        var azure = new Azure(new()
        {
            [$"GET {Account}"] = Answers(Answer(HttpStatusCode.OK, Theirs)),
            [$"GET {ArmContainer}"] = Answers(Answer(HttpStatusCode.OK)),
            [$"GET {BlobContainer}"] = Answers(Answer(HttpStatusCode.Forbidden, "<Error><Code>AuthorizationPermissionMismatch</Code></Error>"))
        });

        // When
        var refused = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => EnsureAsync(azure));

        // Then
        Assert.Contains("Storage Blob Data Contributor", refused.Message);
        Assert.Contains("AuthorizationPermissionMismatch", refused.Message);
        Assert.DoesNotContain(call => call.Call.Contains("roleAssignments"), azure.Calls);
    }

    // Why: giving a role needs more than making storage does. A run that made storage and may not give roles is
    // refused with what to give it, rather than left to fail at init with a blob error.
    [TestMethod]
    public async Task StorageTheRunMade_WithoutLeaveToGiveRoles_IsRefused_SayingWhatToGive()
    {
        // Given
        var azure = new Azure(new()
        {
            [$"GET {Account}"] = Answers(Answer(HttpStatusCode.OK, Made)),
            [$"GET {ArmContainer}"] = Answers(Answer(HttpStatusCode.OK)),
            [$"GET {BlobContainer}"] = Answers(Answer(HttpStatusCode.Forbidden)),
            [$"PUT {Account}/providers/Microsoft.Authorization/roleAssignments/{AzureStateStorageApi.AssignmentName(Store, PrincipalId)}"] =
                Answers(Answer(HttpStatusCode.Forbidden, """{"error":{"code":"AuthorizationFailed"}}"""))
        });

        // When
        var refused = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => EnsureAsync(azure));

        // Then
        Assert.Contains("Role Based Access Control Administrator", refused.Message);
        Assert.Contains("AuthorizationFailed", refused.Message);
    }

    // Why: a storage account's name is global across Azure. One another subscription took is refused with what to do,
    // since asking again would only be refused again.
    [TestMethod]
    public async Task ANameTakenInAzure_IsRefused_AskingForAnother()
    {
        // Given
        var azure = new Azure(new()
        {
            [$"GET {Account}"] = Answers(Answer(HttpStatusCode.NotFound)),
            [$"GET {Group}"] = Answers(Answer(HttpStatusCode.OK)),
            [$"PUT {Account}"] = Answers(Answer(HttpStatusCode.Conflict, """{"error":{"code":"StorageAccountAlreadyTaken"}}"""))
        });

        // When
        var refused = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => EnsureAsync(azure));

        // Then
        Assert.Contains("is taken in Azure", refused.Message);
        Assert.DoesNotContain(call => call.Call == $"PUT {Group}", azure.Calls);
    }

    // Why: a trial or a student's subscription may deploy only to the regions its offer allows, and no role lifts that.
    // Told to give Contributor, an operator who had given it changed nothing; told the regions, they change the location.
    [TestMethod]
    public async Task ALocationAzuresPolicyRefuses_IsRefused_NamingTheRegionsItAllows_AndNoRole()
    {
        // Given
        const string refused = """
            {"error":{"code":"RequestDisallowedByAzure","message":"Resource 'acmetfstate' was disallowed by Azure: This policy maintains a set of best available regions where your subscription can deploy resources.",
            "additionalInfo":[{"type":"PolicyViolation","info":{"evaluationDetails":{"evaluatedExpressions":[
            {"result":"False","expressionKind":"Field","expression":"location","path":"location","expressionValue":"westeurope","targetValue":["swedencentral","northeurope"],"operator":"In"}]}}}]}}
            """;
        var azure = new Azure(new()
        {
            [$"GET {Account}"] = Answers(Answer(HttpStatusCode.NotFound)),
            [$"GET {Group}"] = Answers(Answer(HttpStatusCode.OK)),
            [$"PUT {Account}"] = Answers(Answer(HttpStatusCode.Forbidden, refused))
        });

        // When
        var policy = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => EnsureAsync(azure));

        // Then
        Assert.Contains("A policy on the subscription refused to make storage account acmetfstate in westeurope", policy.Message);
        Assert.Contains("best available regions", policy.Message);
        Assert.Contains("It allows northeurope, swedencentral", policy.Message);
        Assert.DoesNotContain("Contributor", policy.Message);
    }

    // Why: where Azure lists no regions, the refusal still says the location is what to change, and not a role.
    [TestMethod]
    public async Task ALocationAzuresPolicyRefuses_WithNoRegionsListed_AsksForAnotherLocation()
    {
        // Given
        var azure = new Azure(new()
        {
            [$"GET {Account}"] = Answers(Answer(HttpStatusCode.NotFound)),
            [$"GET {Group}"] = Answers(Answer(HttpStatusCode.OK)),
            [$"PUT {Account}"] = Answers(Answer(HttpStatusCode.Forbidden, """{"error":{"code":"RequestDisallowedByAzure"}}"""))
        });

        // When
        var policy = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => EnsureAsync(azure));

        // Then
        Assert.Contains("Name another state location on the subscription", policy.Message);
        Assert.DoesNotContain("Contributor", policy.Message);
    }

    // Why: names are global, so the platform's must differ per subscription, stay the same on every run, and be one
    // Azure takes.
    [TestMethod]
    public void ThePlatformsStorageName_IsTheSubscriptionsOwn_AndOneAzureTakes()
    {
        var name = AzureStateStore.AccountFor(Subscription);

        Assert.AreEqual(name, AzureStateStore.AccountFor(Subscription.ToUpperInvariant()));
        Assert.AreNotEqual(name, AzureStateStore.AccountFor("1e2f3a4b-5c6d-4f5b-9c7d-8f2c6b1e3d4a"));
        Assert.AreEqual(24, name.Length);
        Assert.IsTrue(name.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c)));
    }
}
