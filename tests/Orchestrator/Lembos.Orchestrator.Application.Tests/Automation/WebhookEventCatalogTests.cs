using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Automation.Webhooks;
using Lembos.Orchestrator.Application.Automation.Webhooks.Events;
using Lembos.Orchestrator.Domain.Aggregates.Automation;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Webhooks;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;

namespace Lembos.Orchestrator.Application.Tests.Automation;

/// <summary>The published event catalog: what each type is, what it carries, and which domain events publish it (ADR020).</summary>
[TestClass]
public class WebhookEventCatalogTests
{
    // Why: the files are the contract receivers validate against, and every event names its schema. CI re-exports and
    // diffs, but that fails after a push; this fails on the machine that changed a record.
    [TestMethod]
    public void TheExportedSchemas_MatchTheRecords()
    {
        var directory = Path.Combine(RepositoryRoot(), "contracts", "events");
        var exported = Directory.EnumerateFiles(directory, "*.schema.json")
            .ToDictionary(path => Path.GetFileName(path), path => File.ReadAllText(path).ReplaceLineEndings("\n"), StringComparer.Ordinal);
        var built = WebhookEventSchemas.Render();

        Assert.AreSequenceEqual(built.Keys.Order(StringComparer.Ordinal), exported.Keys.Order(StringComparer.Ordinal),
            "contracts/events/ has a file too many or too few. Run ./scripts/export-event-schemas.sh.");

        foreach (var (file, schema) in built)
            Assert.AreEqual(schema, exported[file], $"contracts/events/{file} is out of date. Run ./scripts/export-event-schemas.sh.");
    }

    // Why: a type the domain lets a webhook subscribe to with no record behind it would be accepted and never sent; a
    // record for a type nobody may choose would be a contract with no event.
    [TestMethod]
    public void TheCatalog_DescribesExactlyTheTypesAWebhookMayChoose()
    {
        Assert.AreSequenceEqual(
            WebhookEventTypes.Subscribable.Select(type => (type.Name, type.Family)),
            WebhookEventCatalog.Subscribable.Select(definition => (definition.Type, definition.Family!.Value)));
    }

    // Why: the version is in the name a receiver binds to and in the schema's address; a record whose name says another
    // version is a v2 published as a v1.
    [TestMethod]
    public void EveryRecord_IsNamedForItsVersion()
    {
        foreach (var definition in WebhookEventCatalog.All)
            Assert.EndsWith($"V{definition.Version}", definition.Payload.Name, $"{definition.Type} carries {definition.Payload.Name}.");
    }

    [TestMethod]
    public void AnEnvelope_IsACloudEvent_CarryingItsTypesSchema()
    {
        // Given
        var definition = WebhookEventCatalog.Of(WebhookEventTypes.Verification);
        var at = new DateTimeOffset(2026, 10, 31, 12, 0, 0, 123, TimeSpan.Zero);
        var data = new WebhookVerificationV1(
            new WebhookEntityV1("webhook", Guid.Empty, "deploy-bot"), new WebhookGroupV1(Guid.Empty, "platform"), "check");

        // When
        var body = WebhookEnvelopeWriter.Write("abc", definition, "https://portal.example.test", "webhook/1", at, data);

        // Then
        Assert.AreEqual(
            """{"specversion":"1.0","id":"abc","source":"https://portal.example.test","type":"dev.lembos.webhook.verification","subject":"webhook/1","time":"2026-10-31T12:00:00.123Z","datacontenttype":"application/json","dataschema":"https://lembos.dev/schemas/events/dev.lembos.webhook.verification.v1.json","data":{"webhook":{"type":"webhook","id":"00000000-0000-0000-0000-000000000000","name":"deploy-bot"},"owner":{"id":"00000000-0000-0000-0000-000000000000","name":"platform"},"message":"check"}}""",
            body);
    }

    // ── The map ──

    private static readonly Guid Id = Guid.CreateVersion7();

    // Why: Unknown is a check asked for again, not an answer; publishing it would tell receivers something broke.
    [TestMethod]
    public void ACheck_PublishesAFailureOrAPass_AndUnknownIsNeither()
    {
        static IReadOnlyList<WebhookCue> Target(VerificationStatus status) =>
            WebhookEventMap.For(new ExecutionTargetVerificationChangedDomainEvent(Id, "eu-west-1", status.ToString(), "message"));

        Assert.AreEqual(WebhookEventTypes.CheckFailed, Target(VerificationStatus.Unreachable).Single().Type);
        Assert.AreEqual(WebhookEventTypes.CheckRecovered, Target(VerificationStatus.Reachable).Single().Type);
        Assert.IsEmpty(Target(VerificationStatus.Unknown));
    }

    [TestMethod]
    public void ACredentialsCheck_NamesWhichUseItWas()
    {
        var cue = WebhookEventMap.For(new CredentialVerificationChangedDomainEvent(
            Id, "platform/github", nameof(CredentialPurpose.SourceAccess), "Git", nameof(VerificationStatus.Unauthorized), "401")).Single();

        Assert.AreEqual(nameof(CredentialPurpose.SourceAccess), cue.Check);
        Assert.AreEqual("Git", cue.Scope);
        Assert.AreEqual(nameof(VerificationStatus.Unauthorized), cue.Status);
    }

    // Why: a gate or a check's group works on no place. Publishing their groups would tell receivers of work that
    // applies nothing.
    [TestMethod]
    public void OnlyAnInstanceStepGroup_PublishesItsStartAndEnd()
    {
        Assert.AreEqual(
            WebhookEventTypes.GroupStarted,
            WebhookEventMap.For(new GroupExecutionReachedDomainEvent(Id, Id, "Provision", 1, "slot-eu", "resource", Id, Id)).Single().Type);
        Assert.IsEmpty(WebhookEventMap.For(new GroupExecutionReachedDomainEvent(Id, Id, "Provision", 1, "gate", "resource", Id, null)));
        Assert.AreEqual(
            WebhookEventTypes.GroupSucceeded,
            WebhookEventMap.For(new GroupExecutionEndedDomainEvent(
                Id, Id, "Provision", 1, "slot-eu", nameof(StepStatus.Succeeded), "resource", Id, Id)).Single().Type);
        Assert.IsEmpty(WebhookEventMap.For(new GroupExecutionEndedDomainEvent(
            Id, Id, "CheckConnection", 1, "target", nameof(StepStatus.Succeeded), "execution-target", Id, null)));
    }

    [TestMethod]
    public void AnInstanceStepGroupsApprovalAndFailure_PublishWithWhatTheyCarry()
    {
        var asked = WebhookEventMap.For(new ApprovalAskedDomainEvent(Id, Id, "Provision", 1, "slot-eu", "approval", "resource", Id, 2)).Single();
        Assert.AreEqual(WebhookEventTypes.GroupAwaitingApproval, asked.Type);
        Assert.AreEqual(2, asked.Count);

        var failed = WebhookEventMap.For(new GroupExecutionFailedDomainEvent(Id, Id, "Provision", 1, "slot-eu", "apply", "resource", Id, "boom")).Single();
        Assert.AreEqual(WebhookEventTypes.GroupFailed, failed.Type);
        Assert.AreEqual("boom", failed.Reason);
        Assert.AreEqual(AutomationEntityTypes.GroupExecution, failed.SubjectType);
    }

    // Why: drift is told once for each finding, as the instance raises it, and a receiver links to the check that found
    // it; drift put right says what put it right, so a receiver that opened an incident knows how it closed.
    [TestMethod]
    public void DriftFoundAndPutRight_PublishAboutThePlacement()
    {
        var check = Guid.CreateVersion7();
        var drifted = WebhookEventMap.For(new WorkloadInstanceDriftDetectedDomainEvent(Id, "resource:x", Id, "eu", check, 3)).Single();
        Assert.AreEqual(WebhookEventTypes.InstanceDrifted, drifted.Type);
        Assert.AreEqual(DeliveryEntityTypes.WorkloadInstance, drifted.SubjectType);
        Assert.AreEqual(3, drifted.Count);
        Assert.AreEqual(check, drifted.CheckId);

        var resolved = WebhookEventMap.For(
            new WorkloadInstanceDriftResolvedDomainEvent(Id, "resource:x", Id, "eu", nameof(DriftResolution.Deployment))).Single();
        Assert.AreEqual(WebhookEventTypes.InstanceDriftResolved, resolved.Type);
        Assert.AreEqual(nameof(DriftResolution.Deployment), resolved.Status);
        Assert.IsTrue(WebhookEventTypes.IsNarrowable(WebhookEventTypes.InstanceDrifted));
    }

    [TestMethod]
    public void AnEventTheCatalogDoesNotTell_PublishesNothing() =>
        Assert.IsEmpty(WebhookEventMap.For(new WorkflowCreatedDomainEvent(Id, "Provision", "environment", Id)));

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Lembos.slnx")))
            directory = directory.Parent;

        return directory?.FullName
            ?? throw new InvalidOperationException("Could not locate the repository root from the test output.");
    }
}
