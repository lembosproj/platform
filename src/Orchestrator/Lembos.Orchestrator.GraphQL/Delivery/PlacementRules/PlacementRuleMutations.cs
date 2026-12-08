using DispatchR;
using Lembos.Orchestrator.Application.Delivery.PlacementRules;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Delivery.PlacementRules;

/// <remarks>Every mutation's payload holds the rule, re-read by the input's id (see ADR009).</remarks>
[MutationType]
public static partial class PlacementRuleMutations
{
    /// <summary>Creates a rule that admits or denies a class of workload to a class of environment.</summary>
    [Operation<CreatePlacementRuleCommand>]
    public static Task<PlacementRulePayload> CreatePlacementRuleAsync(
        CreatePlacementRuleCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            var id = await mediator.SendAsync<CreatePlacementRuleCommand, Guid>(input, cancellationToken);
            return await Reread(id, mediator, cancellationToken);
        }, PlacementRulePayload.Of, PlacementRulePayload.Refused);

    [Operation<UpdatePlacementRuleWorkloadSelectorCommand>]
    public static Task<PlacementRulePayload> UpdatePlacementRuleWorkloadSelectorAsync(
        UpdatePlacementRuleWorkloadSelectorCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<UpdatePlacementRuleWorkloadSelectorCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, PlacementRulePayload.Of, PlacementRulePayload.Refused);

    [Operation<UpdatePlacementRuleEnvironmentSelectorCommand>]
    public static Task<PlacementRulePayload> UpdatePlacementRuleEnvironmentSelectorAsync(
        UpdatePlacementRuleEnvironmentSelectorCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<UpdatePlacementRuleEnvironmentSelectorCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, PlacementRulePayload.Of, PlacementRulePayload.Refused);

    /// <summary>Sets the slots an admitted workload may occupy, or removes that limit. Empty removes it.</summary>
    [Operation<UpdatePlacementRuleAllowedSlotsCommand>]
    public static Task<PlacementRulePayload> UpdatePlacementRuleAllowedSlotsAsync(
        UpdatePlacementRuleAllowedSlotsCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<UpdatePlacementRuleAllowedSlotsCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, PlacementRulePayload.Of, PlacementRulePayload.Refused);

    /// <summary>Switches the rule between admitting and denying.</summary>
    [Operation<ChangePlacementRuleModeCommand>]
    public static Task<PlacementRulePayload> ChangePlacementRuleModeAsync(
        ChangePlacementRuleModeCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ChangePlacementRuleModeCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, PlacementRulePayload.Of, PlacementRulePayload.Refused);

    /// <summary>Changes the tie-break between rules of equal specificity.</summary>
    [Operation<ChangePlacementRulePriorityCommand>]
    public static Task<PlacementRulePayload> ChangePlacementRulePriorityAsync(
        ChangePlacementRulePriorityCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ChangePlacementRulePriorityCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, PlacementRulePayload.Of, PlacementRulePayload.Refused);

    [Operation<RenamePlacementRuleCommand>]
    public static Task<PlacementRulePayload> RenamePlacementRuleAsync(
        RenamePlacementRuleCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RenamePlacementRuleCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, PlacementRulePayload.Of, PlacementRulePayload.Refused);

    [Operation<UpdatePlacementRuleDescriptionCommand>]
    public static Task<PlacementRulePayload> UpdatePlacementRuleDescriptionAsync(
        UpdatePlacementRuleDescriptionCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<UpdatePlacementRuleDescriptionCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, PlacementRulePayload.Of, PlacementRulePayload.Refused);

    /// <summary>Takes the rule out of resolution without retiring it.</summary>
    [Operation<SuspendPlacementRuleCommand>]
    public static Task<PlacementRulePayload> SuspendPlacementRuleAsync(
        SuspendPlacementRuleCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<SuspendPlacementRuleCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, PlacementRulePayload.Of, PlacementRulePayload.Refused);

    [Operation<ResumePlacementRuleCommand>]
    public static Task<PlacementRulePayload> ResumePlacementRuleAsync(
        ResumePlacementRuleCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ResumePlacementRuleCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, PlacementRulePayload.Of, PlacementRulePayload.Refused);

    [Operation<ArchivePlacementRuleCommand>]
    public static Task<PlacementRulePayload> ArchivePlacementRuleAsync(
        ArchivePlacementRuleCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ArchivePlacementRuleCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, PlacementRulePayload.Of, PlacementRulePayload.Refused);

    [Operation<RestorePlacementRuleCommand>]
    public static Task<PlacementRulePayload> RestorePlacementRuleAsync(
        RestorePlacementRuleCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RestorePlacementRuleCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, PlacementRulePayload.Of, PlacementRulePayload.Refused);

    private static async Task<PlacementRuleDto?> Reread(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetPlacementRuleQuery, PlacementRuleDto?>(
            new GetPlacementRuleQuery(id), cancellationToken);
}

public sealed record PlacementRulePayload(PlacementRuleDto? PlacementRule, IReadOnlyList<IMutationError> Errors) : IPayload
{
    internal static PlacementRulePayload Of(PlacementRuleDto? placementRule) => new(placementRule, []);

    internal static PlacementRulePayload Refused(IReadOnlyList<IMutationError> errors) => new(null, errors);
}
