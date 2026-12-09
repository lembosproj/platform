using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Infrastructure;
using Lembos.Core.Versioning;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Versioning;

namespace Lembos.Orchestrator.Application.Infrastructure.Blueprints;

/// <summary>
/// The whole readiness of a blueprint draft. It adds two checks to the aggregate's own reading: whether each input
/// still reads inside its environment contract, which only the other blueprints can say, and whether each generated
/// target reads what its level declares.
/// </summary>
/// <remarks>
/// The publish command and the query both use this one check, so what the version page shows and what publishing
/// refuses come from the same reading (ADR017).
/// </remarks>
internal static class BlueprintReadinessCheck
{
    public static async ValueTask<DraftReadiness> AssessAsync(
        IBlueprintReader blueprints,
        Blueprint blueprint,
        BlueprintVersion version,
        CancellationToken ct)
    {
        // Asked again rather than trusted from the write: a landing zone may have dropped a name since the draft read it.
        var contract = await EnvironmentContractResolver.ForAsync(blueprints, version, ct);

        var outsideContract = version.EveryInput.SelectMany(at =>
            contract.Problems(at.Input).Select(problem => new ReadinessItem(
                at.Level == EnvironmentLevel.Slot ? BlueprintSections.SlotInputs : BlueprintSections.Inputs,
                ReadinessStatus.Blocked,
                problem)));

        List<ReadinessItem> generates = version is not EnvironmentBlueprintVersion { GeneratesTargets.Count: > 0 } environment
            ? []
            :
            [
                new ReadinessItem(BlueprintSections.Generates, ReadinessStatus.Ready, environment.GeneratesTargets.Count == 1
                    ? "1 target."
                    : $"{environment.GeneratesTargets.Count} targets."),
                .. BlueprintCompositions.PublishProblems(environment)
                    .Select(problem => new ReadinessItem(BlueprintSections.Generates, ReadinessStatus.Blocked, problem))
            ];

        return blueprint.ReadinessOf(version).With([.. outsideContract, .. generates]);
    }
}

/// <summary>
/// The status of each section of a draft blueprint version, and so whether the version can be published. Null for a
/// version that is not a draft, because it has nothing left to decide.
/// </summary>
[RequiresPermission(PermissionNames.InfrastructureBlueprintsRead)]
public sealed record GetBlueprintVersionReadinessQuery(Guid VersionId)
    : IQuery<GetBlueprintVersionReadinessQuery, IReadOnlyList<ReadinessSectionDto>?>;

internal sealed class GetBlueprintVersionReadinessQueryHandler(IBlueprintReader blueprints)
    : IRequestHandler<GetBlueprintVersionReadinessQuery, ValueTask<IReadOnlyList<ReadinessSectionDto>?>>
{
    public async ValueTask<IReadOnlyList<ReadinessSectionDto>?> Handle(
        GetBlueprintVersionReadinessQuery request,
        CancellationToken cancellationToken)
    {
        var found = await blueprints.GetVersionByIdAsync(request.VersionId, cancellationToken)
                    ?? throw new NotFoundException("Blueprint Version", request.VersionId);

        if (found.Status != VersionStatus.Draft)
            return null;

        var blueprint = await blueprints.GetAsync(found.BlueprintId, cancellationToken)
                        ?? throw new NotFoundException(BlueprintHandlers.EntityType, found.BlueprintId);

        // The aggregate's own instance, so the reading is of the version it holds.
        var version = blueprint.FindVersion(request.VersionId)!;

        return ReadinessSectionDto.From(await BlueprintReadinessCheck.AssessAsync(blueprints, blueprint, version, cancellationToken));
    }
}
