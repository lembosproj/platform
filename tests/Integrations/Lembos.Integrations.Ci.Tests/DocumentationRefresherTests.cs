using System.Text.Json;

namespace Lembos.Integrations.Ci.Tests;

/// <summary>What refresh-documentation reads from its inputs, sends to the platform, and makes of the answer.</summary>
[TestClass]
public class DocumentationRefresherTests
{
    private static readonly ChangedFiles NotKnown = new([], "nothing was there before this push");

    private static string Asked(int reads) => Payload($"\"errors\":[],\"reads\":{reads}");

    private static string Refused(string type, string message) =>
        Payload($"\"reads\":null,\"errors\":[{{\"__typename\":\"{type}\",\"message\":\"{message}\"}}]");

    private static string Payload(string fields) =>
        """{"data":{"refreshDocumentationOnPush":{"__typename":"DocumentationReadsPayload",FIELDS}}}"""
            .Replace("FIELDS", fields, StringComparison.Ordinal);

    private static Dictionary<string, string?> Pipeline()
    {
        var environment = PipelineInputsTests.Complete();
        environment.Remove("LEMBOS_REPOSITORY");
        environment["LEMBOS_SOURCE_REPOSITORY"] = "https://github.com/acme/payments";
        environment["LEMBOS_SOURCE_REF"] = "refs/heads/main";
        environment["LEMBOS_SOURCE_BEFORE"] = new string('a', 40);
        return environment;
    }

    private static Task<int> RefreshAsync(ChangedFiles changed, StandInPlatform platform)
    {
        var inputs = new PipelineInputs(Pipeline());
        return DocumentationRefresher.RefreshAsync(
            PlatformConnection.Read(inputs)!, DocumentationRefresh.Read(inputs), changed, platform, CancellationToken.None);
    }

    [TestMethod]
    public void WithNoInputGiven_ThePushIsThePipelinesOwn()
    {
        // When
        var push = DocumentationRefresh.Read(new PipelineInputs(Pipeline()));

        // Then
        Assert.AreEqual("https://github.com/acme/payments", push.Repository);
        Assert.AreEqual("refs/heads/main", push.Ref);
        Assert.IsNull(push.ChangedFiles);
        Assert.AreEqual(new string('a', 40), push.Before);
        Assert.AreEqual(new string('b', 40), push.After);
    }

    [TestMethod]
    public void AnInputGiven_WinsOverThePipelinesOwn()
    {
        // Given
        var environment = Pipeline();
        environment["LEMBOS_REPOSITORY"] = "git@github.com:acme/payments.git";
        environment["LEMBOS_REF"] = "docs";
        environment["LEMBOS_CHANGED_FILES"] = "docs/run.md\r\n\n  docs/first use.md\n";

        // When
        var push = DocumentationRefresh.Read(new PipelineInputs(environment));

        // Then
        Assert.AreEqual("git@github.com:acme/payments.git", push.Repository);
        Assert.AreEqual("docs", push.Ref);
        Assert.AreSequenceEqual(["docs/run.md", "docs/first use.md"], push.ChangedFiles!);
    }

    // Why: a job on main that pushes generated pages to another branch gives that branch as the ref. The files main's own
    // push changed would match nothing there, and the step would succeed with the documentation left old.
    [TestMethod]
    [DataRow("docs-site", null)]
    [DataRow("main", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public void AnotherRefThanThePipelinesOwn_IsNotComparedByThePipelinesCommits(string given, string? before)
    {
        // Given
        var environment = Pipeline();
        environment["LEMBOS_REF"] = given;

        // When
        var push = DocumentationRefresh.Read(new PipelineInputs(environment));

        // Then
        Assert.AreEqual(given, push.Ref);
        Assert.AreEqual(before, push.Before);
    }

    // Why: the platform takes an empty list for files that are not known and reads everything on the ref, so a push
    // known to change nothing must not be sent at all.
    [TestMethod]
    public async Task APushKnownToChangeNoFile_AsksForNothing()
    {
        // Given
        var platform = new StandInPlatform(Array.Empty<string>());

        // When
        var reads = await RefreshAsync(new ChangedFiles([]), platform);

        // Then
        Assert.AreEqual(0, reads);
        Assert.IsEmpty(platform.Requests);
    }

    [TestMethod]
    public void WithNothingToNameThePush_TheInputsAreNamedAsMissing()
    {
        // Given
        var inputs = new PipelineInputs(new Dictionary<string, string?>());

        // When
        DocumentationRefresh.Read(inputs);

        // Then
        Assert.AreSequenceEqual(
            ["'repository' is required (LEMBOS_REPOSITORY is empty).", "'ref' is required (LEMBOS_REF is empty)."],
            inputs.Problems);
    }

    [TestMethod]
    public async Task ThePush_IsSentAsItIs_AndTheReadsCounted()
    {
        // Given
        var platform = new StandInPlatform(StandInPlatform.Token, Asked(2));

        // When
        var reads = await RefreshAsync(new ChangedFiles(["docs/run.md", "src/Program.cs"]), platform);

        // Then
        Assert.AreEqual(2, reads);
        var sent = platform.Requests.Single(request => request.Path == "/graphql");
        Assert.AreEqual("Bearer token-1", sent.Authorization);

        using var body = JsonDocument.Parse(sent.Body);
        var input = body.RootElement.GetProperty("variables").GetProperty("input");
        Assert.AreEqual("https://github.com/acme/payments", input.GetProperty("repository").GetString());
        Assert.AreEqual("refs/heads/main", input.GetProperty("ref").GetString());
        Assert.AreSequenceEqual(
            ["docs/run.md", "src/Program.cs"],
            [.. input.GetProperty("changedPaths").EnumerateArray().Select(path => path.GetString()!)]);
    }

    [TestMethod]
    public async Task APushThatTouchedNothing_IsNoFailure()
    {
        // Given
        var platform = new StandInPlatform(StandInPlatform.Token, Asked(0));

        // When / Then
        Assert.AreEqual(0, await RefreshAsync(new ChangedFiles(["src/Program.cs"]), platform));
    }

    // Why: a read of the same documentation that starts or ends as the push is taken changes the same row. Failing the
    // team's pipeline for it would be a red build about nothing they did.
    [TestMethod]
    public async Task ARaceWithARead_IsAskedAgain()
    {
        // Given
        var platform = new StandInPlatform(
            StandInPlatform.Token, Refused("ConcurrencyError", "Someone else changed it first."), Asked(1));

        // When / Then
        Assert.AreEqual(1, await RefreshAsync(NotKnown, platform));
    }

    [TestMethod]
    public async Task ARaceEveryTime_IsReported_AfterThreeTries()
    {
        // Given
        var race = Refused("ConcurrencyError", "Someone else changed it first.");
        var platform = new StandInPlatform(StandInPlatform.Token, race, race, race);

        // When
        var failure = await Assert.ThrowsExactlyAsync<PipelineFailure>(() => RefreshAsync(NotKnown, platform));

        // Then
        StringAssert.Contains(failure.Details.Single(), "[PRECONDITION_FAILED]");
        Assert.AreEqual(3, platform.Requests.Count(request => request.Path == "/graphql"));
    }

    [TestMethod]
    public async Task AMissingPermission_FailsInThePlatformsOwnWords()
    {
        // Given
        var platform = new StandInPlatform(StandInPlatform.Token,
            """{"errors":[{"message":"You need 'catalog:documentation:refresh'.","extensions":{"code":"FORBIDDEN"}}],"data":null}""");

        // When
        var failure = await Assert.ThrowsExactlyAsync<PipelineFailure>(() => RefreshAsync(NotKnown, platform));

        // Then
        Assert.AreEqual("You need 'catalog:documentation:refresh'. [FORBIDDEN]", failure.Details.Single());
    }
}
