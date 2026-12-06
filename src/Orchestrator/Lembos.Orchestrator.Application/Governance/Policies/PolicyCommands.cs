using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Governance;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Authorization;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Application.Mapping;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Application.Governance.Policies;

internal static class PolicyHandlers
{
    internal const string EntityType = "Policy";

    internal static ValueTask<Policy> LoadAsync(
        IPolicyRepository repository,
        IOwnershipGuard ownership,
        Guid id,
        CancellationToken ct) =>
        OwnedEntities.LoadReachableAsync(
            repository.GetAsync, ownership, id, EntityType, policy => policy.Name.ToString(), ct);

    /// <summary>
    /// The policy, after a reach check, with <paramref name="versionId"/> on it. A missing version is NotFound, not a
    /// refusal, because the caller referred to something that is not there.
    /// </summary>
    internal static async ValueTask<Policy> LoadDraftAsync(
        IPolicyRepository repository,
        IOwnershipGuard ownership,
        Guid id,
        Guid versionId,
        CancellationToken ct)
    {
        var policy = await LoadAsync(repository, ownership, id, ct);

        return policy.FindVersion(versionId) is null ? throw new NotFoundException("Policy Version", versionId) : policy;
    }

    /// <summary>
    /// Stops the work waiting for <paramref name="policy"/>'s approvals from waiting for them, once the policy no longer
    /// gates work. Work that then owes nobody goes on (see <see cref="GroupExecution.ReleaseApprovalsOf"/>).
    /// </summary>
    internal static async ValueTask ReleaseWaitingApprovalsAsync(
        IGroupExecutionRepository executions, Policy policy, string because, Guid? byId, CancellationToken ct)
    {
        foreach (var execution in await executions.ListWaitingForApprovalAsync(ct))
            execution.ReleaseApprovalsOf(policy.Id, because, byId);
    }

    internal static async ValueTask EnsureNameIsFreeAsync(
        IPolicyRepository repository,
        Domain.SeedWork.QualifiedName name,
        Guid? exceptId,
        CancellationToken ct)
    {
        var existing = await repository.GetByQualifiedNameAsync(name, ct);
        if (existing is not null && existing.Id != exceptId)
            throw new OrchestratorDomainException($"A policy named '{name}' already exists.");
    }
}

/// <param name="Category">
/// A <c>PolicyCategory</c> value, for example <c>ReleaseGuard</c> or <c>ChangeWindow</c>.
/// </param>
[RequiresPermission(PermissionNames.GovernancePoliciesWrite)]
public sealed record CreatePolicyCommand(
    string Name,
    Guid OwnerId,
    string Category,
    PolicyScopeDto? Scope = null,
    string? Description = null) : ICommand<CreatePolicyCommand>;

internal sealed class CreatePolicyCommandHandler(
    IPolicyRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<CreatePolicyCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(CreatePolicyCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var name = RequestMapping.ToQualifiedName(request.Name);

        await ownership.EnsureReachesAsync(request.OwnerId, name.ToString(), cancellationToken);
        await PolicyHandlers.EnsureNameIsFreeAsync(repository, name, null, cancellationToken);

        var policy = new Policy(
            name,
            request.OwnerId,
            RequestMapping.ToEnum<PolicyCategory>(request.Category, "policy category"),
            GovernanceHandlerSupport.ToScope(request.Scope),
            request.Description,
            actorId);

        repository.Add(policy);
        return policy.Id;
    }
}

[RequiresPermission(PermissionNames.GovernancePoliciesWrite)]
public sealed record RenamePolicyCommand(Guid Id, string Name, long? ExpectedConcurrencyToken = null)
    : ICommand<RenamePolicyCommand>, IExpectsConcurrencyToken;

internal sealed class RenamePolicyCommandHandler(
    IPolicyRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<RenamePolicyCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RenamePolicyCommand request, CancellationToken cancellationToken)
    {
        var policy = await PolicyHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);
        var name = RequestMapping.ToQualifiedName(request.Name);

        await PolicyHandlers.EnsureNameIsFreeAsync(repository, name, policy.Id, cancellationToken);

        policy.Rename(name, principal.PrincipalId);
        repository.Update(policy);
        return policy.Id;
    }
}

[RequiresPermission(PermissionNames.GovernancePoliciesWrite)]
public sealed record UpdatePolicyDescriptionCommand(Guid Id, string? Description, long? ExpectedConcurrencyToken = null)
    : ICommand<UpdatePolicyDescriptionCommand>, IExpectsConcurrencyToken;

internal sealed class UpdatePolicyDescriptionCommandHandler(
    IPolicyRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<UpdatePolicyDescriptionCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(UpdatePolicyDescriptionCommand request, CancellationToken cancellationToken)
    {
        var policy = await PolicyHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);
        policy.UpdateDescription(request.Description, principal.PrincipalId);
        repository.Update(policy);
        return policy.Id;
    }
}

[RequiresPermission(PermissionNames.GovernancePoliciesWrite)]
public sealed record ChangePolicyCategoryCommand(Guid Id, string Category)
    : ICommand<ChangePolicyCategoryCommand>;

internal sealed class ChangePolicyCategoryCommandHandler(
    IPolicyRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<ChangePolicyCategoryCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ChangePolicyCategoryCommand request, CancellationToken cancellationToken)
    {
        var policy = await PolicyHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);
        policy.ChangeCategory(
            RequestMapping.ToEnum<PolicyCategory>(request.Category, "policy category"), principal.PrincipalId);
        repository.Update(policy);
        return policy.Id;
    }
}

[RequiresPermission(PermissionNames.GovernancePoliciesWrite)]
public sealed record UpdatePolicyScopeCommand(Guid Id, PolicyScopeDto? Scope)
    : ICommand<UpdatePolicyScopeCommand>;

internal sealed class UpdatePolicyScopeCommandHandler(
    IPolicyRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<UpdatePolicyScopeCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(UpdatePolicyScopeCommand request, CancellationToken cancellationToken)
    {
        var policy = await PolicyHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);
        policy.UpdateScope(GovernanceHandlerSupport.ToScope(request.Scope), principal.PrincipalId);
        repository.Update(policy);
        return policy.Id;
    }
}

[RequiresPermission(PermissionNames.GovernancePoliciesWrite)]
public sealed record ChangePolicyOwnerCommand(Guid Id, Guid OwnerId, long? ExpectedConcurrencyToken = null)
    : ICommand<ChangePolicyOwnerCommand>, IExpectsConcurrencyToken;

internal sealed class ChangePolicyOwnerCommandHandler(
    IPolicyRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<ChangePolicyOwnerCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ChangePolicyOwnerCommand request, CancellationToken cancellationToken)
    {
        var policy = await PolicyHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);
        await ownership.EnsureReachesAsync(request.OwnerId, policy.Name.ToString(), cancellationToken);

        policy.ChangeOwner(request.OwnerId, principal.PrincipalId);
        repository.Update(policy);
        return policy.Id;
    }
}

/// <summary>
/// Starts a version as a draft: empty, or with everything that <c>CopyFromVersionId</c> decides. Everything after that
/// is saved one section at a time, in the same place where the version is read (ADR017). Nothing the draft says gates
/// anything until it is published.
/// </summary>
/// <remarks>Returns the new version's id, because the caller cannot work it out.</remarks>
[RequiresPermission(PermissionNames.GovernancePoliciesWrite)]
public sealed record DraftPolicyVersionCommand(
    Guid Id,
    string VersionTag,
    Guid? CopyFromVersionId = null,
    string? Description = null) : ICommand<DraftPolicyVersionCommand>;

internal sealed class DraftPolicyVersionCommandHandler(
    IPolicyRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<DraftPolicyVersionCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(DraftPolicyVersionCommand request, CancellationToken cancellationToken)
    {
        var policy = await PolicyHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);

        var version = policy.DraftNewVersion(
            request.VersionTag, request.CopyFromVersionId, request.Description, principal.PrincipalId);

        repository.Update(policy);
        return version.Id;
    }
}

/// <summary>
/// Adds a version and publishes it in one step, so it starts gating at once. It is for a caller that holds the whole
/// version, and the version must meet the same readiness that a draft must meet to be published.
/// </summary>
/// <remarks>Returns the new version's id, because the caller cannot work it out.</remarks>
/// <param name="Enforcement">
/// <c>Enforce</c> blocks, <c>Warn</c> and <c>Audit</c> record and let the intent through. Introducing a
/// rule in Warn first is how a guardrail gets adopted without an outage.
/// </param>
/// <param name="EvaluationPhase">
/// When the rules run: <c>PlanTime</c>, <c>PreDeploy</c>, <c>PromotionTime</c> or <c>DecommissionTime</c>.
/// </param>
/// <param name="Conditions">
/// Which intents the version applies to, for example <c>environment.stage = prod</c>, as distinct from what it
/// requires of them. This version does not govern at all an intent for which a condition does not hold.
/// </param>
/// <param name="ApprovalRequirement">
/// How many distinct people must agree to an intent this version covers, and what they must hold.
/// </param>
/// <param name="ReleaseQueue">
/// How a destination that the version covers takes releases that arrive while another release deploys there:
/// <c>NewestWins</c>, <c>InOrder</c> or <c>Alongside</c>. Only for promotion-time versions (ADR015).
/// </param>
/// <param name="ExternalEvaluatorRef">
/// For a condition that the declarative form cannot express (OPA, CEL). A version that delegates to an external
/// evaluator is never treated as passed until the evaluator answers.
/// </param>
[RequiresPermission(PermissionNames.GovernancePoliciesWrite)]
public sealed record PublishPolicyVersionCommand(
    Guid Id,
    string VersionTag,
    string Enforcement,
    string EvaluationPhase,
    IReadOnlyList<PolicyRuleInput>? Rules = null,
    string? ExternalEvaluatorRef = null,
    string? Description = null,
    IReadOnlyList<PolicyRuleInput>? Conditions = null,
    PolicyApprovalRequirementDto? ApprovalRequirement = null,
    string? ReleaseQueue = null) : ICommand<PublishPolicyVersionCommand>;

internal sealed class PublishPolicyVersionCommandHandler(
    IPolicyRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<PublishPolicyVersionCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(PublishPolicyVersionCommand request, CancellationToken cancellationToken)
    {
        var policy = await PolicyHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);

        var version = policy.PublishNewVersion(
            request.VersionTag,
            RequestMapping.ToEnum<PolicyEnforcement>(request.Enforcement, "enforcement"),
            RequestMapping.ToEnum<PolicyEvaluationPhase>(request.EvaluationPhase, "evaluation phase"),
            PolicyRuleMapping.ToRules(request.Rules),
            request.ExternalEvaluatorRef,
            request.Description,
            principal.PrincipalId,
            PolicyRuleMapping.ToRules(request.Conditions),
            GovernanceHandlerSupport.ToApproval(request.ApprovalRequirement),
            GovernanceHandlerSupport.ToReleaseQueue(request.ReleaseQueue));

        repository.Update(policy);
        return version.Id;
    }
}

// ── A draft, section by section (ADR017) ──

/// <param name="Enforcement"><c>Enforce</c>, <c>Warn</c> or <c>Audit</c>.</param>
/// <param name="EvaluationPhase">
/// <c>PlanTime</c>, <c>PreDeploy</c>, <c>PromotionTime</c> or <c>DecommissionTime</c>.
/// </param>
[RequiresPermission(PermissionNames.GovernancePoliciesWrite)]
public sealed record SetPolicyDraftEnforcementCommand(
    Guid Id,
    Guid VersionId,
    string Enforcement,
    string EvaluationPhase,
    long? ExpectedConcurrencyToken = null) : ICommand<SetPolicyDraftEnforcementCommand>, IExpectsConcurrencyToken;

internal sealed class SetPolicyDraftEnforcementCommandHandler(
    IPolicyRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<SetPolicyDraftEnforcementCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(SetPolicyDraftEnforcementCommand request, CancellationToken cancellationToken)
    {
        var policy = await PolicyHandlers.LoadDraftAsync(repository, ownership, request.Id, request.VersionId, cancellationToken);

        policy.SetDraftEnforcement(
            request.VersionId,
            RequestMapping.ToEnum<PolicyEnforcement>(request.Enforcement, "enforcement"),
            RequestMapping.ToEnum<PolicyEvaluationPhase>(request.EvaluationPhase, "evaluation phase"),
            principal.PrincipalId);

        repository.Update(policy);
        return policy.Id;
    }
}

/// <summary>
/// Which intents a draft applies to, sent whole. An empty list applies the draft to everything in its scope.
/// </summary>
[RequiresPermission(PermissionNames.GovernancePoliciesWrite)]
public sealed record SetPolicyDraftConditionsCommand(
    Guid Id,
    Guid VersionId,
    IReadOnlyList<PolicyRuleInput> Conditions,
    long? ExpectedConcurrencyToken = null) : ICommand<SetPolicyDraftConditionsCommand>, IExpectsConcurrencyToken;

internal sealed class SetPolicyDraftConditionsCommandHandler(
    IPolicyRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<SetPolicyDraftConditionsCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(SetPolicyDraftConditionsCommand request, CancellationToken cancellationToken)
    {
        var policy = await PolicyHandlers.LoadDraftAsync(repository, ownership, request.Id, request.VersionId, cancellationToken);

        policy.SetDraftConditions(request.VersionId, PolicyRuleMapping.ToRules(request.Conditions), principal.PrincipalId);

        repository.Update(policy);
        return policy.Id;
    }
}

/// <summary>What a draft requires, sent whole.</summary>
[RequiresPermission(PermissionNames.GovernancePoliciesWrite)]
public sealed record SetPolicyDraftRulesCommand(
    Guid Id,
    Guid VersionId,
    IReadOnlyList<PolicyRuleInput> Rules,
    long? ExpectedConcurrencyToken = null) : ICommand<SetPolicyDraftRulesCommand>, IExpectsConcurrencyToken;

internal sealed class SetPolicyDraftRulesCommandHandler(
    IPolicyRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<SetPolicyDraftRulesCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(SetPolicyDraftRulesCommand request, CancellationToken cancellationToken)
    {
        var policy = await PolicyHandlers.LoadDraftAsync(repository, ownership, request.Id, request.VersionId, cancellationToken);

        policy.SetDraftRules(request.VersionId, PolicyRuleMapping.ToRules(request.Rules), principal.PrincipalId);

        repository.Update(policy);
        return policy.Id;
    }
}

/// <summary>Who must agree to an intent that a draft covers. When none is given, nobody is asked.</summary>
[RequiresPermission(PermissionNames.GovernancePoliciesWrite)]
public sealed record SetPolicyDraftApprovalCommand(
    Guid Id,
    Guid VersionId,
    PolicyApprovalRequirementDto? ApprovalRequirement,
    long? ExpectedConcurrencyToken = null) : ICommand<SetPolicyDraftApprovalCommand>, IExpectsConcurrencyToken;

internal sealed class SetPolicyDraftApprovalCommandHandler(
    IPolicyRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<SetPolicyDraftApprovalCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(SetPolicyDraftApprovalCommand request, CancellationToken cancellationToken)
    {
        var policy = await PolicyHandlers.LoadDraftAsync(repository, ownership, request.Id, request.VersionId, cancellationToken);

        policy.SetDraftApproval(
            request.VersionId, GovernanceHandlerSupport.ToApproval(request.ApprovalRequirement), principal.PrincipalId);

        repository.Update(policy);
        return policy.Id;
    }
}

/// <param name="ReleaseQueue">
/// <c>NewestWins</c>, <c>InOrder</c> or <c>Alongside</c>. When none is given, the draft says nothing about the release
/// queue (ADR015).
/// </param>
[RequiresPermission(PermissionNames.GovernancePoliciesWrite)]
public sealed record SetPolicyDraftReleaseQueueCommand(
    Guid Id,
    Guid VersionId,
    string? ReleaseQueue,
    long? ExpectedConcurrencyToken = null) : ICommand<SetPolicyDraftReleaseQueueCommand>, IExpectsConcurrencyToken;

internal sealed class SetPolicyDraftReleaseQueueCommandHandler(
    IPolicyRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<SetPolicyDraftReleaseQueueCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(SetPolicyDraftReleaseQueueCommand request, CancellationToken cancellationToken)
    {
        var policy = await PolicyHandlers.LoadDraftAsync(repository, ownership, request.Id, request.VersionId, cancellationToken);

        policy.SetDraftReleaseQueue(
            request.VersionId, GovernanceHandlerSupport.ToReleaseQueue(request.ReleaseQueue), principal.PrincipalId);

        repository.Update(policy);
        return policy.Id;
    }
}

[RequiresPermission(PermissionNames.GovernancePoliciesWrite)]
public sealed record SetPolicyDraftNotesCommand(
    Guid Id,
    Guid VersionId,
    string? Description,
    long? ExpectedConcurrencyToken = null) : ICommand<SetPolicyDraftNotesCommand>, IExpectsConcurrencyToken;

internal sealed class SetPolicyDraftNotesCommandHandler(
    IPolicyRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<SetPolicyDraftNotesCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(SetPolicyDraftNotesCommand request, CancellationToken cancellationToken)
    {
        var policy = await PolicyHandlers.LoadDraftAsync(repository, ownership, request.Id, request.VersionId, cancellationToken);

        policy.SetDraftNotes(request.VersionId, request.Description, principal.PrincipalId);

        repository.Update(policy);
        return policy.Id;
    }
}

[RequiresPermission(PermissionNames.GovernancePoliciesWrite)]
public sealed record RenamePolicyDraftCommand(Guid Id, Guid VersionId, string VersionTag, long? ExpectedConcurrencyToken = null)
    : ICommand<RenamePolicyDraftCommand>, IExpectsConcurrencyToken;

internal sealed class RenamePolicyDraftCommandHandler(
    IPolicyRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<RenamePolicyDraftCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RenamePolicyDraftCommand request, CancellationToken cancellationToken)
    {
        var policy = await PolicyHandlers.LoadDraftAsync(repository, ownership, request.Id, request.VersionId, cancellationToken);

        policy.RenameDraftVersion(request.VersionId, request.VersionTag, principal.PrincipalId);

        repository.Update(policy);
        return policy.Id;
    }
}

[RequiresPermission(PermissionNames.GovernancePoliciesWrite)]
public sealed record DiscardPolicyDraftCommand(Guid Id, Guid VersionId) : ICommand<DiscardPolicyDraftCommand>;

internal sealed class DiscardPolicyDraftCommandHandler(
    IPolicyRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<DiscardPolicyDraftCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(DiscardPolicyDraftCommand request, CancellationToken cancellationToken)
    {
        var policy = await PolicyHandlers.LoadDraftAsync(repository, ownership, request.Id, request.VersionId, cancellationToken);

        policy.DiscardDraftVersion(request.VersionId, principal.PrincipalId);

        repository.Update(policy);
        return policy.Id;
    }
}

[RequiresPermission(PermissionNames.GovernancePoliciesWrite)]
public sealed record PublishExistingPolicyVersionCommand(Guid Id, Guid VersionId)
    : ICommand<PublishExistingPolicyVersionCommand>;

internal sealed class PublishExistingPolicyVersionCommandHandler(
    IPolicyRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<PublishExistingPolicyVersionCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        PublishExistingPolicyVersionCommand request,
        CancellationToken cancellationToken)
    {
        var policy = await PolicyHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);
        policy.PublishVersion(request.VersionId, principal.PrincipalId);
        repository.Update(policy);
        return policy.Id;
    }
}

[RequiresPermission(PermissionNames.GovernancePoliciesWrite)]
public sealed record DeprecatePolicyVersionCommand(Guid Id, Guid VersionId, string Reason)
    : ICommand<DeprecatePolicyVersionCommand>;

internal sealed class DeprecatePolicyVersionCommandHandler(
    IPolicyRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<DeprecatePolicyVersionCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(DeprecatePolicyVersionCommand request, CancellationToken cancellationToken)
    {
        var policy = await PolicyHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);
        policy.DeprecateVersion(request.VersionId, request.Reason, principal.PrincipalId);
        repository.Update(policy);
        return policy.Id;
    }
}

[RequiresPermission(PermissionNames.GovernancePoliciesWrite)]
public sealed record WithdrawPolicyVersionCommand(Guid Id, Guid VersionId, string Reason)
    : ICommand<WithdrawPolicyVersionCommand>;

internal sealed class WithdrawPolicyVersionCommandHandler(
    IPolicyRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<WithdrawPolicyVersionCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(WithdrawPolicyVersionCommand request, CancellationToken cancellationToken)
    {
        var policy = await PolicyHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);
        policy.WithdrawVersion(request.VersionId, request.Reason, principal.PrincipalId);
        repository.Update(policy);
        return policy.Id;
    }
}

/// <summary>Stops the policy gating anything without discarding it, for a rule under review.</summary>
[RequiresPermission(PermissionNames.GovernancePoliciesArchive)]
public sealed record SuspendPolicyCommand(Guid Id, string Reason)
    : ICommand<SuspendPolicyCommand>;

internal sealed class SuspendPolicyCommandHandler(
    IPolicyRepository repository,
    IGroupExecutionRepository executions,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<SuspendPolicyCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(SuspendPolicyCommand request, CancellationToken cancellationToken)
    {
        var policy = await PolicyHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);
        policy.Suspend(request.Reason, principal.PrincipalId);
        repository.Update(policy);

        await PolicyHandlers.ReleaseWaitingApprovalsAsync(
            executions, policy, $"was suspended: {request.Reason.Trim()}", principal.PrincipalId,
            cancellationToken);
        return policy.Id;
    }
}

[RequiresPermission(PermissionNames.GovernancePoliciesArchive)]
public sealed record ResumePolicyCommand(Guid Id) : ICommand<ResumePolicyCommand>;

internal sealed class ResumePolicyCommandHandler(
    IPolicyRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<ResumePolicyCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ResumePolicyCommand request, CancellationToken cancellationToken)
    {
        var policy = await PolicyHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);
        policy.Resume(principal.PrincipalId);
        repository.Update(policy);
        return policy.Id;
    }
}

[RequiresPermission(PermissionNames.GovernancePoliciesArchive)]
public sealed record ArchivePolicyCommand(Guid Id, string Reason)
    : ICommand<ArchivePolicyCommand>;

internal sealed class ArchivePolicyCommandHandler(
    IPolicyRepository repository,
    IGroupExecutionRepository executions,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<ArchivePolicyCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ArchivePolicyCommand request, CancellationToken cancellationToken)
    {
        var policy = await PolicyHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);
        policy.Archive(request.Reason, principal.PrincipalId);
        repository.Update(policy);

        await PolicyHandlers.ReleaseWaitingApprovalsAsync(
            executions, policy, $"was archived: {request.Reason.Trim()}", principal.PrincipalId,
            cancellationToken);
        return policy.Id;
    }
}

[RequiresPermission(PermissionNames.GovernancePoliciesArchive)]
public sealed record RestorePolicyCommand(Guid Id) : ICommand<RestorePolicyCommand>;

internal sealed class RestorePolicyCommandHandler(
    IPolicyRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<RestorePolicyCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RestorePolicyCommand request, CancellationToken cancellationToken)
    {
        var policy = await PolicyHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);
        policy.Restore(principal.PrincipalId);
        repository.Update(policy);
        return policy.Id;
    }
}
