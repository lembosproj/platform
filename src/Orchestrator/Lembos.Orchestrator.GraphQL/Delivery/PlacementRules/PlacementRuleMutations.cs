using DispatchR;
using Lembos.Orchestrator.Application.Delivery.PlacementRules;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Delivery.PlacementRules;

/// <remarks>Every mutation returns the rule, re-read by the input's id (see ADR009).</remarks>
[MutationType]
public static partial class PlacementRuleMutations
{
    /// <summary>Creates a rule that admits or denies a class of workload to a class of environment.</summary>
    [Operation<CreatePlacementRuleCommand>]
    public static async Task<PlacementRuleDto?> CreatePlacementRuleAsync(
        CreatePlacementRuleCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        var id = await mediator.SendAsync<CreatePlacementRuleCommand, Guid>(input, cancellationToken);
        return await Reread(id, mediator, cancellationToken);
    }

    [Operation<UpdatePlacementRuleWorkloadSelectorCommand>]
    public static async Task<PlacementRuleDto?> UpdatePlacementRuleWorkloadSelectorAsync(
        UpdatePlacementRuleWorkloadSelectorCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<UpdatePlacementRuleWorkloadSelectorCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<UpdatePlacementRuleEnvironmentSelectorCommand>]
    public static async Task<PlacementRuleDto?> UpdatePlacementRuleEnvironmentSelectorAsync(
        UpdatePlacementRuleEnvironmentSelectorCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<UpdatePlacementRuleEnvironmentSelectorCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Sets the slots an admitted workload may occupy, or removes that limit. Empty removes it.</summary>
    [Operation<UpdatePlacementRuleAllowedSlotsCommand>]
    public static async Task<PlacementRuleDto?> UpdatePlacementRuleAllowedSlotsAsync(
        UpdatePlacementRuleAllowedSlotsCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<UpdatePlacementRuleAllowedSlotsCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Switches the rule between admitting and denying.</summary>
    [Operation<ChangePlacementRuleModeCommand>]
    public static async Task<PlacementRuleDto?> ChangePlacementRuleModeAsync(
        ChangePlacementRuleModeCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ChangePlacementRuleModeCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Changes the tie-break between rules of equal specificity.</summary>
    [Operation<ChangePlacementRulePriorityCommand>]
    public static async Task<PlacementRuleDto?> ChangePlacementRulePriorityAsync(
        ChangePlacementRulePriorityCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ChangePlacementRulePriorityCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<RenamePlacementRuleCommand>]
    public static async Task<PlacementRuleDto?> RenamePlacementRuleAsync(
        RenamePlacementRuleCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RenamePlacementRuleCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<UpdatePlacementRuleDescriptionCommand>]
    public static async Task<PlacementRuleDto?> UpdatePlacementRuleDescriptionAsync(
        UpdatePlacementRuleDescriptionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<UpdatePlacementRuleDescriptionCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Takes the rule out of resolution without retiring it.</summary>
    [Operation<SuspendPlacementRuleCommand>]
    public static async Task<PlacementRuleDto?> SuspendPlacementRuleAsync(
        SuspendPlacementRuleCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<SuspendPlacementRuleCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<ResumePlacementRuleCommand>]
    public static async Task<PlacementRuleDto?> ResumePlacementRuleAsync(
        ResumePlacementRuleCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ResumePlacementRuleCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<ArchivePlacementRuleCommand>]
    public static async Task<PlacementRuleDto?> ArchivePlacementRuleAsync(
        ArchivePlacementRuleCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ArchivePlacementRuleCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<RestorePlacementRuleCommand>]
    public static async Task<PlacementRuleDto?> RestorePlacementRuleAsync(
        RestorePlacementRuleCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RestorePlacementRuleCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    private static async Task<PlacementRuleDto?> Reread(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetPlacementRuleQuery, PlacementRuleDto?>(
            new GetPlacementRuleQuery(id), cancellationToken);
}
