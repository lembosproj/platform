using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Environment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Application.Delivery.Environments;

/// <summary>One output of a level, as the workloads that run on the environment would read it now.</summary>
/// <param name="Json">The value as JSON. Null when nothing answers it yet, or when it is sensitive.</param>
/// <param name="OverridesFoundation">
/// Whether this is a foundation output that a slot publishes its own value for. It is listed under the slot, because
/// the slot's value is the one read there.
/// </param>
public sealed record EnvironmentOutputValueDto(string Name, string? Json, bool Sensitive, bool OverridesFoundation = false);

/// <summary>
/// The values of one level of an environment version's blueprint, resolved as a provision would resolve them.
/// </summary>
/// <param name="Level">An <c>EnvironmentLevel</c>: <c>Foundation</c> or <c>Slot</c>.</param>
/// <param name="SlotName">
/// The slot it was resolved for. A slot level's values and dimensions are read from this slot.
/// </param>
/// <param name="InputsJson">
/// Every input the level takes, as one JSON object. Parts that nothing answers are left out.
/// </param>
/// <param name="Unresolved">
/// References that named something not known yet, as written. Most often this is a provision's output.
/// </param>
public sealed record EnvironmentVersionValuesDto(
    string Level,
    string SlotName,
    string InputsJson,
    IReadOnlyList<string> Unresolved,
    IReadOnlyList<EnvironmentOutputValueDto> Outputs);

/// <summary>The resolved values of each level of an environment version: the foundation once, then each slot.</summary>
/// <param name="Foundation">The foundation, built once for every slot.</param>
/// <param name="Slots">
/// Each slot, in the version's order: its slot level, and the foundation's outputs it overrides.
/// </param>
public sealed record EnvironmentVersionResolutionDto(
    EnvironmentVersionValuesDto Foundation,
    IReadOnlyList<EnvironmentVersionValuesDto> Slots);

/// <summary>
/// What an environment version's blueprint takes and publishes, worked out for every level in one answer. It holds
/// the values that the version and each slot supply, the blueprint's own answers resolved against the environment, its
/// target and each slot, and the outputs as a reader would find them. Null when the blueprint version that the version
/// names does not exist or is not an environment blueprint version.
/// </summary>
/// <remarks>
/// It gathers the values the same way a provision does (<see cref="ResolutionContexts"/>,
/// <see cref="InputResolver"/>), so what the version page shows is what a provision would be called with. A draft is
/// resolved against the realisation that exists now, because its outputs read that realisation until the draft is
/// built.
/// <para>
/// <b>One answer for every level</b>, because every reader wants all of them: the readiness band and the Inputs &amp;
/// outputs tab. Asking for one level at a time would cost a query per slot. When a slot publishes its own value for a
/// declared output, the foundation shows the version's value and the slot carries its own. Which value belongs to which
/// level is decided here once, and no page works it out again.
/// </para>
/// </remarks>
[RequiresPermission(PermissionNames.DeliveryEnvironmentsRead)]
public sealed record GetEnvironmentVersionResolutionQuery(Guid Id, Guid VersionId)
    : IQuery<GetEnvironmentVersionResolutionQuery, EnvironmentVersionResolutionDto?>;

internal sealed class GetEnvironmentVersionResolutionQueryHandler(
    IEnvironmentReader environments,
    IEnvironmentInstanceReader instances,
    IExecutionTargetReader targets,
    IBlueprintReader blueprints)
    : IRequestHandler<GetEnvironmentVersionResolutionQuery, ValueTask<EnvironmentVersionResolutionDto?>>
{
    public async ValueTask<EnvironmentVersionResolutionDto?> Handle(
        GetEnvironmentVersionResolutionQuery request,
        CancellationToken cancellationToken)
    {
        var environment = await environments.GetAsync(request.Id, cancellationToken)
                          ?? throw new NotFoundException(EnvironmentHandlers.EntityType, request.Id);
        var version = environment.FindVersion(request.VersionId)
                      ?? throw new NotFoundException("Environment Version", request.VersionId);

        return await EnvironmentVersionResolution.ResolveAsync(
            environment, version, instances, targets, blueprints, cancellationToken);
    }
}

/// <summary>Works out the values of every level of an environment version, as a provision gathers them.</summary>
/// <remarks>
/// The query and the readiness reading both use it. The readiness cautions are the references that this leaves
/// unresolved.
/// </remarks>
internal static class EnvironmentVersionResolution
{
    public static async ValueTask<EnvironmentVersionResolutionDto?> ResolveAsync(
        Environment environment,
        EnvironmentVersion version,
        IEnvironmentInstanceReader instances,
        IExecutionTargetReader targets,
        IBlueprintReader blueprints,
        CancellationToken cancellationToken)
    {
        if (await blueprints.GetVersionByIdAsync<EnvironmentBlueprintVersion>(version.BlueprintVersionRef.Id, cancellationToken)
            is not { } blueprintVersion)
        {
            return null;
        }

        var overridden = version.Slots.SelectMany(slot => slot.OutputOverrides).Select(output => output.Name)
            .ToHashSet(StringComparer.Ordinal);

        // Every version declares at least one slot, so the foundation is always resolved.
        EnvironmentVersionValuesDto? foundation = null;
        var slots = new List<EnvironmentVersionValuesDto>();

        foreach (var slot in version.Slots)
        {
            var instance = await instances.GetForSlotAsync(environment.Id, slot.Name, cancellationToken);

            // Each level reads the target it runs against, which is the level's own to say.
            async ValueTask<ResolutionContext> ContextAsync(BlueprintTool level) =>
                ResolutionContexts.For(
                    null, environment, version, slot.Name, instance,
                    await InstanceTargetResolver.FindAsync(environment, version, slot.Name, instance, level, targets, blueprints, cancellationToken),
                    null, null, blueprintVersion);

            var context = await ContextAsync(blueprintVersion.SlotTool ?? blueprintVersion.Tool);

            // The foundation, from the first slot as a provision is started from one — with no slot's dimensions,
            // and the version's own value wherever a slot publishes its own (ADR005).
            foundation ??= Values(
                EnvironmentLevel.Foundation, slot, (await ContextAsync(blueprintVersion.Tool)).ForFoundation(), version.InputValues,
                [.. blueprintVersion.OutputsAt(EnvironmentLevel.Foundation).Select(output => (EnvironmentLevel.Foundation, output))],
                name => overridden.Contains(name) ? version.FindOutput(name) : version.FindOutput(name, slot.Name),
                fromVersion: overridden);

            var overrides = slot.OutputOverrides.Select(output => output.Name).ToHashSet(StringComparer.Ordinal);

            slots.Add(Values(
                EnvironmentLevel.Slot, slot, context, slot.InputValues,
                [
                    .. blueprintVersion.OutputsAt(EnvironmentLevel.Foundation).Where(output => overrides.Contains(output.Name))
                        .Select(output => (EnvironmentLevel.Foundation, output)),
                    .. blueprintVersion.OutputsAt(EnvironmentLevel.Slot).Select(output => (EnvironmentLevel.Slot, output))
                ],
                name => version.FindOutput(name, slot.Name),
                fromVersion: null));
        }

        return new EnvironmentVersionResolutionDto(foundation!, slots);

        EnvironmentVersionValuesDto Values(
            EnvironmentLevel level,
            SlotDefinition slot,
            ResolutionContext context,
            IReadOnlyList<InputValue> supplying,
            IEnumerable<(EnvironmentLevel Level, OutputDefinition Output)> outputs,
            Func<string, EnvironmentOutput?> declared,
            IReadOnlySet<string>? fromVersion)
        {
            // What the version or the slot supplies stands where a spec's values would, resolved against the same
            // context, as a provision resolves them.
            var supplied = InputResolver.Resolve(supplying, context);
            var resolution = InputResolver.ResolveDeclared([.. blueprintVersion.InputsAt(level)], context, supplied.Json);

            return new EnvironmentVersionValuesDto(
                level.ToString(),
                slot.Name,
                resolution.Json ?? "{}",
                [.. supplied.Unresolved, .. resolution.Unresolved],
                [
                    // The foundation's first, then the level's own, each in its tool's order.
                    .. outputs.Select(at =>
                        at.Output.Sensitive || declared(at.Output.Name)?.Sensitive == true
                            ? new EnvironmentOutputValueDto(at.Output.Name, null, Sensitive: true, Overrides(at.Level))
                            : new EnvironmentOutputValueDto(
                                at.Output.Name,
                                fromVersion?.Contains(at.Output.Name) == true
                                    ? declared(at.Output.Name)?.Json
                                    : context.EnvironmentOutputs.GetValueOrDefault(at.Output.Name),
                                Sensitive: false,
                                Overrides(at.Level)))
                ]);

            bool Overrides(EnvironmentLevel publishedAt) => level == EnvironmentLevel.Slot && publishedAt == EnvironmentLevel.Foundation;
        }
    }
}
