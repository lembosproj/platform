using DispatchR;
using Lembos.Orchestrator.Application.Governance.Policies;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Governance.Policies;

/// <remarks>
/// Every mutation's payload holds the policy, re-read by the id in its input (see ADR009). The two drafting commands
/// return the new version's id, so a re-read of the returned value would answer null.
/// </remarks>
[MutationType]
public static partial class PolicyMutations
{
    [Operation<CreatePolicyCommand>]
    public static Task<PolicyPayload> CreatePolicyAsync(
        CreatePolicyCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            var id = await mediator.SendAsync<CreatePolicyCommand, Guid>(input, cancellationToken);
            return await Reread(id, mediator, cancellationToken);
        }, PolicyPayload.Of, PolicyPayload.Refused);

    [Operation<RenamePolicyCommand>]
    public static Task<PolicyPayload> RenamePolicyAsync(
        RenamePolicyCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RenamePolicyCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, PolicyPayload.Of, PolicyPayload.Refused);

    [Operation<UpdatePolicyDescriptionCommand>]
    public static Task<PolicyPayload> UpdatePolicyDescriptionAsync(
        UpdatePolicyDescriptionCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<UpdatePolicyDescriptionCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, PolicyPayload.Of, PolicyPayload.Refused);

    [Operation<ChangePolicyCategoryCommand>]
    public static Task<PolicyPayload> ChangePolicyCategoryAsync(
        ChangePolicyCategoryCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ChangePolicyCategoryCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, PolicyPayload.Of, PolicyPayload.Refused);

    [Operation<UpdatePolicyScopeCommand>]
    public static Task<PolicyPayload> UpdatePolicyScopeAsync(
        UpdatePolicyScopeCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<UpdatePolicyScopeCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, PolicyPayload.Of, PolicyPayload.Refused);

    [Operation<ChangePolicyOwnerCommand>]
    public static Task<PolicyPayload> ChangePolicyOwnerAsync(
        ChangePolicyOwnerCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ChangePolicyOwnerCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, PolicyPayload.Of, PolicyPayload.Refused);

    [Operation<DraftPolicyVersionCommand>]
    public static Task<PolicyPayload> DraftPolicyVersionAsync(
        DraftPolicyVersionCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<DraftPolicyVersionCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, PolicyPayload.Of, PolicyPayload.Refused);

    [Operation<SetPolicyDraftEnforcementCommand>]
    public static Task<PolicyPayload> SetPolicyDraftEnforcementAsync(
        SetPolicyDraftEnforcementCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<SetPolicyDraftEnforcementCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, PolicyPayload.Of, PolicyPayload.Refused);

    [Operation<SetPolicyDraftConditionsCommand>]
    public static Task<PolicyPayload> SetPolicyDraftConditionsAsync(
        SetPolicyDraftConditionsCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<SetPolicyDraftConditionsCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, PolicyPayload.Of, PolicyPayload.Refused);

    [Operation<SetPolicyDraftRulesCommand>]
    public static Task<PolicyPayload> SetPolicyDraftRulesAsync(
        SetPolicyDraftRulesCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<SetPolicyDraftRulesCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, PolicyPayload.Of, PolicyPayload.Refused);

    [Operation<SetPolicyDraftApprovalCommand>]
    public static Task<PolicyPayload> SetPolicyDraftApprovalAsync(
        SetPolicyDraftApprovalCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<SetPolicyDraftApprovalCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, PolicyPayload.Of, PolicyPayload.Refused);

    [Operation<SetPolicyDraftReleaseQueueCommand>]
    public static Task<PolicyPayload> SetPolicyDraftReleaseQueueAsync(
        SetPolicyDraftReleaseQueueCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<SetPolicyDraftReleaseQueueCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, PolicyPayload.Of, PolicyPayload.Refused);

    [Operation<SetPolicyDraftNotesCommand>]
    public static Task<PolicyPayload> SetPolicyDraftNotesAsync(
        SetPolicyDraftNotesCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<SetPolicyDraftNotesCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, PolicyPayload.Of, PolicyPayload.Refused);

    /// <summary>Corrects a draft's tag.</summary>
    [Operation<RenamePolicyDraftCommand>]
    public static Task<PolicyPayload> RenamePolicyDraftAsync(
        RenamePolicyDraftCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RenamePolicyDraftCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, PolicyPayload.Of, PolicyPayload.Refused);

    /// <summary>Removes a draft outright, freeing its tag.</summary>
    [Operation<DiscardPolicyDraftCommand>]
    public static Task<PolicyPayload> DiscardPolicyDraftAsync(
        DiscardPolicyDraftCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<DiscardPolicyDraftCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, PolicyPayload.Of, PolicyPayload.Refused);

    [Operation<PublishPolicyVersionCommand>]
    public static Task<PolicyPayload> PublishPolicyVersionAsync(
        PublishPolicyVersionCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<PublishPolicyVersionCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, PolicyPayload.Of, PolicyPayload.Refused);

    [Operation<PublishExistingPolicyVersionCommand>]
    public static Task<PolicyPayload> PublishExistingPolicyVersionAsync(
        PublishExistingPolicyVersionCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<PublishExistingPolicyVersionCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, PolicyPayload.Of, PolicyPayload.Refused);

    /// <summary>Marks a version as discouraged without withdrawing it.</summary>
    [Operation<DeprecatePolicyVersionCommand>]
    public static Task<PolicyPayload> DeprecatePolicyVersionAsync(
        DeprecatePolicyVersionCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<DeprecatePolicyVersionCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, PolicyPayload.Of, PolicyPayload.Refused);

    [Operation<WithdrawPolicyVersionCommand>]
    public static Task<PolicyPayload> WithdrawPolicyVersionAsync(
        WithdrawPolicyVersionCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<WithdrawPolicyVersionCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, PolicyPayload.Of, PolicyPayload.Refused);

    [Operation<SuspendPolicyCommand>]
    public static Task<PolicyPayload> SuspendPolicyAsync(
        SuspendPolicyCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<SuspendPolicyCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, PolicyPayload.Of, PolicyPayload.Refused);

    [Operation<ResumePolicyCommand>]
    public static Task<PolicyPayload> ResumePolicyAsync(
        ResumePolicyCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ResumePolicyCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, PolicyPayload.Of, PolicyPayload.Refused);

    [Operation<ArchivePolicyCommand>]
    public static Task<PolicyPayload> ArchivePolicyAsync(
        ArchivePolicyCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ArchivePolicyCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, PolicyPayload.Of, PolicyPayload.Refused);

    [Operation<RestorePolicyCommand>]
    public static Task<PolicyPayload> RestorePolicyAsync(
        RestorePolicyCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RestorePolicyCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, PolicyPayload.Of, PolicyPayload.Refused);
    private static async Task<PolicyModel?> Reread(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetPolicyByIdQuery, PolicyModel?>(
            new GetPolicyByIdQuery(id), cancellationToken);
}

public sealed record PolicyPayload(PolicyModel? Policy, IReadOnlyList<IMutationError> Errors) : IPayload
{
    internal static PolicyPayload Of(PolicyModel? policy) => new(policy, []);

    internal static PolicyPayload Refused(IReadOnlyList<IMutationError> errors) => new(null, errors);
}
