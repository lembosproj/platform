using Lembos.Core.Governance;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Governance.Policies;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.Versioning;
using Lembos.Orchestrator.Infrastructure.ReadStores.Governance;
using Lembos.Orchestrator.Infrastructure.Repositories.Governance;

namespace Lembos.Orchestrator.Application.Tests.Governance;

/// <summary>
/// A policy version started empty and drafted section by section, or published whole, through the handlers and the
/// database (ADR017).
/// </summary>
[TestClass]
public class PolicyDraftHandlerTests
{
    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    private async Task<(Guid ActorId, Policy Policy)> SeedAsync()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var policy = TestData.Policy(owner.Id, actor.Id);
        _database.Context.Policies.Add(policy);
        await _database.Context.SaveChangesAsync();
        return (actor.Id, policy);
    }

    private async Task<Guid> SendAsync<TCommand>(
        Guid actorId,
        TCommand command,
        Func<PolicyRepository, TestPrincipal, TestOwnershipGuard, Func<TCommand, CancellationToken, ValueTask<Guid>>> handler)
    {
        await using var writing = _database.NewContext();
        var id = await handler(new PolicyRepository(writing), new TestPrincipal(actorId), new TestOwnershipGuard())(
            command, CancellationToken.None);
        await writing.SaveChangesAsync();
        return id;
    }

    private async Task<IReadOnlyList<ReadinessSectionDto>?> ReadinessAsync(Guid policyId, Guid versionId)
    {
        await using var reading = _database.NewContext();
        return await new GetPolicyVersionReadinessQueryHandler(new PolicyRepository(reading))
            .Handle(new GetPolicyVersionReadinessQuery(policyId, versionId), CancellationToken.None);
    }

    // Why: an approval is stored as the version's own columns, and a draft copied from a version holding one shared its
    // instance — two owners of one row, refused on save as an unexpected error. Only a save shows it.
    [TestMethod]
    public async Task ADraftCopiedFromAVersionWithAnApproval_IsSaved()
    {
        // Given
        var (actorId, policy) = await SeedAsync();
        policy.PublishNewVersion("1.0.0", PolicyEnforcement.Enforce, PolicyEvaluationPhase.BeforeDeploy, [], null, null, actorId,
            approvalRequirement: new PolicyApprovalRequirement(1));
        await _database.Context.SaveChangesAsync();
        var published = policy.Versions.Single();

        // When
        var draftId = await SendAsync(actorId, new StartPolicyDraftCommand(policy.Id, "1.1.0", published.Id),
            (policies, principal, ownership) => new StartPolicyDraftCommandHandler(policies, principal, ownership).Handle);

        // Then
        await using var reading = _database.NewContext();
        var draft = (await new PolicyRepository(reading).GetAsync(policy.Id))!.FindVersion(draftId)!;
        Assert.AreEqual(1, draft.ApprovalRequirement!.Approvers);
    }

    // Why: rules, conditions and an approval are JSON-columned; a section saved on its own is one load, one change and
    // one save, and a mapping mistake — a rule lost, a condition stored as a rule — hides from domain tests.
    [TestMethod]
    public async Task ADraftStartedEmpty_KeepsEachSectionSaved_AndIsReadyOnceItAsksSomething()
    {
        // Given
        var (actorId, policy) = await SeedAsync();
        var draftId = await SendAsync(actorId, new StartPolicyDraftCommand(policy.Id, "1.0.0"),
            (policies, principal, ownership) => new StartPolicyDraftCommandHandler(policies, principal, ownership).Handle);
        var empty = await ReadinessAsync(policy.Id, draftId);

        // When
        await SendAsync(actorId, new SetPolicyDraftConditionsCommand(policy.Id, draftId,
                [new PolicyRuleInput(Comparison: new ComparisonRuleInput("environment.stage", "Equals", "prod"))]),
            (policies, principal, ownership) => new SetPolicyDraftConditionsCommandHandler(policies, principal, ownership).Handle);
        await SendAsync(actorId, new SetPolicyDraftRulesCommand(policy.Id, draftId,
                Signed),
            (policies, principal, ownership) => new SetPolicyDraftRulesCommandHandler(policies, principal, ownership).Handle);
        await SendAsync(actorId, new SetPolicyDraftApprovalCommand(policy.Id, draftId, new PolicyApprovalRequirementDto(2)),
            (policies, principal, ownership) => new SetPolicyDraftApprovalCommandHandler(policies, principal, ownership).Handle);

        // Then
        await using var reading = _database.NewContext();
        var draft = (await new PolicyRepository(reading).GetAsync(policy.Id))!.FindVersion(draftId)!;
        Assert.HasCount(1, draft.Conditions);
        Assert.HasCount(1, draft.Rules);
        Assert.AreEqual(2, draft.ApprovalRequirement!.Approvers);

        Assert.AreEqual(ReadinessStatus.Blocked, empty!.Single(section => section.Section == PolicySections.Rules).Status);
        Assert.IsTrue((await ReadinessAsync(policy.Id, draftId))!.All(section => section.Status == ReadinessStatus.Ready));
    }

    private static readonly IReadOnlyList<PolicyRuleInput> Signed =
        [new PolicyRuleInput(Comparison: new ComparisonRuleInput("artifact.is-signed", "Equals", "true", "Must be signed."))];

    // Why: a rule's message is all an edit may change, and the column is told it changed by the rules' equality — which
    // left the message out, so the reworded refusal was never written and the old one stayed.
    [TestMethod]
    public async Task ARuleReworded_IsSaved()
    {
        // Given
        var (actorId, policy) = await SeedAsync();
        var draftId = await DraftAsync(actorId, policy.Id);
        await SetDraftRulesAsync(actorId, policy.Id, draftId, Signed);

        // When
        await SetDraftRulesAsync(actorId, policy.Id, draftId,
            [new PolicyRuleInput(Comparison: new ComparisonRuleInput("artifact.is-signed", "Equals", "true", "Sign it first."))]);

        // Then
        await using var reading = _database.NewContext();
        var draft = (await new PolicyRepository(reading).GetAsync(policy.Id))!.FindVersion(draftId)!;
        Assert.AreEqual("Sign it first.", draft.Rules.Single().Message);
    }

    // Why: a rule is written as one member per type and read as a type each; a member mapped to the wrong rule, or a
    // field dropped on the way out, would show an author something other than what they saved.
    [TestMethod]
    public async Task EachTypeOfRule_IsReadAsItWasWritten()
    {
        // Given
        var (actorId, policy) = await SeedAsync();
        var draftId = await DraftAsync(actorId, policy.Id);

        // When
        await SetDraftRulesAsync(actorId, policy.Id, draftId,
        [
            new PolicyRuleInput(Presence: new PresenceRuleInput("artifact.source-repository", Present: false)),
            new PolicyRuleInput(Comparison: new ComparisonRuleInput("artifact.is-signed", "NotEquals", "false")),
            new PolicyRuleInput(Membership: new MembershipRuleInput("environment.stage", ["prod", "staging"], Excluded: true)),
            new PolicyRuleInput(Pattern: new PatternRuleInput("artifact.source-repository", "github.com/acme/*", "Acme only."))
        ]);

        // Then
        await using var reading = _database.NewContext();
        var rules = (await new PolicyReadStore(reading).GetVersionsForPoliciesAsync([policy.Id]))[policy.Id]
            .Single(version => version.Id == draftId).Rules;
        Assert.AreSequenceEqual(
            [
                new PresenceRuleModel("artifact.source-repository", "NotExists", null, Present: false),
                new ComparisonRuleModel("artifact.is-signed", "NotEquals", null, "NotEquals", "false"),
                new PatternRuleModel("artifact.source-repository", "Matches", "Acme only.", "github.com/acme/*")
            ],
            [.. rules.Where(rule => rule is not MembershipRuleModel)]);

        var membership = (MembershipRuleModel)rules.Single(rule => rule is MembershipRuleModel);
        Assert.AreEqual("NotIn", membership.Operator);
        Assert.IsTrue(membership.Excluded);
        Assert.AreSequenceEqual(["prod", "staging"], [.. membership.Values]);
    }

    // Why: the wire says a rule's type by which member is set; none or two leaves nothing to say which rule it is.
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ARuleGivenAsNoTypeOrTwo_IsRefused(bool two)
    {
        // Given
        var (actorId, policy) = await SeedAsync();
        var draftId = await DraftAsync(actorId, policy.Id);
        var rule = two
            ? new PolicyRuleInput(
                Presence: new PresenceRuleInput("artifact.source-repository"),
                Pattern: new PatternRuleInput("artifact.source-repository", "github.com/*"))
            : new PolicyRuleInput();

        // When
        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(
            () => SetDraftRulesAsync(actorId, policy.Id, draftId, [rule]));

        // Then
        Assert.Contains(two ? "2 were given" : "none was given", refused.Message);
    }

    private Task<Guid> SetDraftRulesAsync(Guid actorId, Guid policyId, Guid draftId, IReadOnlyList<PolicyRuleInput> rules) =>
        SendAsync(actorId, new SetPolicyDraftRulesCommand(policyId, draftId, rules),
            (policies, principal, ownership) => new SetPolicyDraftRulesCommandHandler(policies, principal, ownership).Handle);

    private Task<Guid> PublishAsync(Guid actorId, Guid policyId, PolicyApprovalRequirementDto approval) =>
        SendAsync(actorId,
            new PublishPolicyVersionCommand(policyId, "1.0.0", "Enforce", "BeforeDeploy", Signed, ApprovalRequirement: approval),
            (policies, principal, ownership) => new PublishPolicyVersionCommandHandler(policies, principal, ownership).Handle);

    private Task<Guid> DraftAsync(Guid actorId, Guid policyId) =>
        SendAsync(actorId, new StartPolicyDraftCommand(policyId, "1.1.0"),
            (policies, principal, ownership) => new StartPolicyDraftCommandHandler(policies, principal, ownership).Handle);

    private Task<Guid> SetDraftApprovalAsync(Guid actorId, Guid policyId, Guid draftId, PolicyApprovalRequirementDto approval) =>
        SendAsync(actorId, new SetPolicyDraftApprovalCommand(policyId, draftId, approval),
            (policies, principal, ownership) => new SetPolicyDraftApprovalCommandHandler(policies, principal, ownership).Handle);

    // Why: whose members a policy asks crosses the wire as a string. Lost on the way in or out, a policy written for the
    // owning group alone would ask the groups above as well, and its editor would show the default.
    [TestMethod]
    public async Task AnApprovalsScope_IsKept_WhenPublishedAndWhenDrafted_AndIsRead()
    {
        // Given
        var (actorId, policy) = await SeedAsync();

        // When
        var publishedId = await PublishAsync(actorId, policy.Id, new PolicyApprovalRequirementDto(2, "OwningGroup"));
        var draftId = await DraftAsync(actorId, policy.Id);
        await SetDraftApprovalAsync(actorId, policy.Id, draftId, new PolicyApprovalRequirementDto(1));

        // Then
        await using var reading = _database.NewContext();
        var stored = (await new PolicyRepository(reading).GetAsync(policy.Id))!;
        Assert.AreEqual(new PolicyApprovalRequirement(2, ApproverScope.OwningGroup), stored.FindVersion(publishedId)!.ApprovalRequirement);
        Assert.AreEqual(new PolicyApprovalRequirement(1), stored.FindVersion(draftId)!.ApprovalRequirement, "No scope is the default.");

        var read = (await new PolicyReadStore(reading).GetVersionsForPoliciesAsync([policy.Id]))[policy.Id]
            .ToDictionary(version => version.Id);
        Assert.AreEqual(new PolicyApprovalRequirementDto(2, "OwningGroup"), read[publishedId].ApprovalRequirement);
        Assert.AreEqual(new PolicyApprovalRequirementDto(1, "OwningGroupAndAbove"), read[draftId].ApprovalRequirement);
    }

    // Why: a scope is a closed set. Read as the default where it is not one of them, a mistyped scope would widen the
    // policy to the groups above without anybody choosing that.
    [TestMethod]
    public async Task AnUnknownApproverScope_IsRefused_NamingTheAcceptedValues()
    {
        // Given
        var (actorId, policy) = await SeedAsync();
        var draftId = await DraftAsync(actorId, policy.Id);
        var unknown = new PolicyApprovalRequirementDto(1, "Everybody");

        // When
        var publishing = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(
            () => PublishAsync(actorId, policy.Id, unknown));
        var drafting = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(
            () => SetDraftApprovalAsync(actorId, policy.Id, draftId, unknown));

        // Then
        const string refused = "'Everybody' is not a valid approver scope. Accepted values: OWNING_GROUP_AND_ABOVE, OWNING_GROUP.";
        Assert.AreEqual(refused, publishing.Message);
        Assert.AreEqual(refused, drafting.Message);
    }
}
