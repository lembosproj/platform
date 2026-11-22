using DispatchR;
using Lembos.Orchestrator.Application.Governance.Policies;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Governance.Policies;

/// <remarks>
/// Every mutation returns the policy, re-read by the id in its input (see ADR009). The two drafting commands return
/// the new version's id, so a re-read of the returned value would answer null.
/// </remarks>
[MutationType]
public static partial class PolicyMutations
{
    [Operation<CreatePolicyCommand>]
    public static async Task<PolicyModel?> CreatePolicyAsync(
        CreatePolicyCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        var id = await mediator.SendAsync<CreatePolicyCommand, Guid>(input, cancellationToken);
        return await Reread(id, mediator, cancellationToken);
    }

    [Operation<RenamePolicyCommand>]
    public static async Task<PolicyModel?> RenamePolicyAsync(
        RenamePolicyCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RenamePolicyCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<UpdatePolicyDescriptionCommand>]
    public static async Task<PolicyModel?> UpdatePolicyDescriptionAsync(
        UpdatePolicyDescriptionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<UpdatePolicyDescriptionCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<ChangePolicyCategoryCommand>]
    public static async Task<PolicyModel?> ChangePolicyCategoryAsync(
        ChangePolicyCategoryCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ChangePolicyCategoryCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<UpdatePolicyScopeCommand>]
    public static async Task<PolicyModel?> UpdatePolicyScopeAsync(
        UpdatePolicyScopeCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<UpdatePolicyScopeCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<ChangePolicyOwnerCommand>]
    public static async Task<PolicyModel?> ChangePolicyOwnerAsync(
        ChangePolicyOwnerCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ChangePolicyOwnerCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<DraftPolicyVersionCommand>]
    public static async Task<PolicyModel?> DraftPolicyVersionAsync(
        DraftPolicyVersionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<DraftPolicyVersionCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<SetPolicyDraftEnforcementCommand>]
    public static async Task<PolicyModel?> SetPolicyDraftEnforcementAsync(
        SetPolicyDraftEnforcementCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<SetPolicyDraftEnforcementCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<SetPolicyDraftConditionsCommand>]
    public static async Task<PolicyModel?> SetPolicyDraftConditionsAsync(
        SetPolicyDraftConditionsCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<SetPolicyDraftConditionsCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<SetPolicyDraftRulesCommand>]
    public static async Task<PolicyModel?> SetPolicyDraftRulesAsync(
        SetPolicyDraftRulesCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<SetPolicyDraftRulesCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<SetPolicyDraftApprovalCommand>]
    public static async Task<PolicyModel?> SetPolicyDraftApprovalAsync(
        SetPolicyDraftApprovalCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<SetPolicyDraftApprovalCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<SetPolicyDraftReleaseQueueCommand>]
    public static async Task<PolicyModel?> SetPolicyDraftReleaseQueueAsync(
        SetPolicyDraftReleaseQueueCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<SetPolicyDraftReleaseQueueCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<SetPolicyDraftNotesCommand>]
    public static async Task<PolicyModel?> SetPolicyDraftNotesAsync(
        SetPolicyDraftNotesCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<SetPolicyDraftNotesCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Corrects a draft's tag.</summary>
    [Operation<RenamePolicyDraftCommand>]
    public static async Task<PolicyModel?> RenamePolicyDraftAsync(
        RenamePolicyDraftCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RenamePolicyDraftCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Removes a draft outright, freeing its tag.</summary>
    [Operation<DiscardPolicyDraftCommand>]
    public static async Task<PolicyModel?> DiscardPolicyDraftAsync(
        DiscardPolicyDraftCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<DiscardPolicyDraftCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<PublishPolicyVersionCommand>]
    public static async Task<PolicyModel?> PublishPolicyVersionAsync(
        PublishPolicyVersionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<PublishPolicyVersionCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<PublishExistingPolicyVersionCommand>]
    public static async Task<PolicyModel?> PublishExistingPolicyVersionAsync(
        PublishExistingPolicyVersionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<PublishExistingPolicyVersionCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Marks a version as discouraged without withdrawing it.</summary>
    [Operation<DeprecatePolicyVersionCommand>]
    public static async Task<PolicyModel?> DeprecatePolicyVersionAsync(
        DeprecatePolicyVersionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<DeprecatePolicyVersionCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<WithdrawPolicyVersionCommand>]
    public static async Task<PolicyModel?> WithdrawPolicyVersionAsync(
        WithdrawPolicyVersionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<WithdrawPolicyVersionCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<SuspendPolicyCommand>]
    public static async Task<PolicyModel?> SuspendPolicyAsync(
        SuspendPolicyCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<SuspendPolicyCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<ResumePolicyCommand>]
    public static async Task<PolicyModel?> ResumePolicyAsync(
        ResumePolicyCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ResumePolicyCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<ArchivePolicyCommand>]
    public static async Task<PolicyModel?> ArchivePolicyAsync(
        ArchivePolicyCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ArchivePolicyCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<RestorePolicyCommand>]
    public static async Task<PolicyModel?> RestorePolicyAsync(
        RestorePolicyCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RestorePolicyCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }
    private static async Task<PolicyModel?> Reread(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetPolicyByIdQuery, PolicyModel?>(
            new GetPolicyByIdQuery(id), cancellationToken);
}
