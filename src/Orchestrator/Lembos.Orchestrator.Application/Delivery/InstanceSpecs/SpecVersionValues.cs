using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Application.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Resources;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Delivery.InstanceSpecs;

/// <summary>
/// The values of a spec version's inputs in one place where it runs, resolved as a placement there would resolve them.
/// </summary>
/// <param name="SlotName">
/// The slot the values were resolved for: the slot asked for, or else the first slot that the version names there.
/// </param>
/// <param name="InputsJson">
/// Every input the blueprint takes, as one JSON object. A part of the object that nothing answers is absent.
/// </param>
/// <param name="Unresolved">
/// References that named something not known yet, as they were written. Most often this is a dependency that is not
/// provisioned yet.
/// </param>
/// <param name="Values">
/// The values the place reads, layered as it reads them (<see cref="InputLayering"/>). A member of a merged list is
/// named by its position after the merge. Each value comes with the layer it comes from, so a reader can tell where
/// each value is set.
/// </param>
public sealed record SpecVersionValuesDto(
    string SlotName,
    string InputsJson,
    IReadOnlyList<string> Unresolved,
    IReadOnlyList<LayeredValueDto>? Values = null);

/// <summary>A value a place reads, and the layer it comes from.</summary>
/// <param name="Layer"><c>Common</c>, <c>Environment</c> or <c>Slot</c>.</param>
public sealed record LayeredValueDto(string Layer, InputValueDto Value);

/// <summary>
/// The values of a spec version's inputs in one environment, or in one slot of it. They are the version's values
/// with the environment's values over them, and the slot's values over those when a slot is asked for. Then come the
/// blueprint's own answers and its defaults. All of them are resolved against the environment, its target and the
/// slot. When no slot is asked for, the slot is the first one that the version runs in. Null when the version does not
/// run there.
/// </summary>
/// <remarks>
/// This gathers the values the same way a placement does (<see cref="ResolutionContexts"/>,
/// <see cref="InputResolver"/>), so a layer's "possible value" on the version page is what the placement would be
/// given. There is no build here. A value that reads the artifact stays unresolved until a release says which build it
/// is. Configuration belongs to a deploy and is merged when the deploy runs.
/// </remarks>
[RequiresPermission(PermissionNames.CatalogComponentsRead)]
public sealed record GetInstanceSpecVersionValuesQuery(Guid Id, Guid VersionId, Guid EnvironmentId, string? SlotName = null)
    : IQuery<GetInstanceSpecVersionValuesQuery, SpecVersionValuesDto?>;

internal sealed class GetInstanceSpecVersionValuesQueryHandler(
    IInstanceSpecReader specs,
    IComponentReader components,
    IResourceReader resources,
    IEnvironmentReader environments,
    IEnvironmentInstanceReader instances,
    IExecutionTargetReader targets,
    IBlueprintReader blueprints,
    IWorkloadInstanceReader workloadInstances)
    : IRequestHandler<GetInstanceSpecVersionValuesQuery, ValueTask<SpecVersionValuesDto?>>
{
    public async ValueTask<SpecVersionValuesDto?> Handle(
        GetInstanceSpecVersionValuesQuery request,
        CancellationToken cancellationToken)
    {
        var spec = await specs.GetAsync(request.Id, cancellationToken)
                   ?? throw new NotFoundException(InstanceSpecHandlers.EntityType, request.Id);
        var version = spec.FindVersion(request.VersionId)
                      ?? throw new NotFoundException("Instance Spec Version", request.VersionId);

        var environmentRef = EntityRef.To(DeliveryEntityTypes.Environment, request.EnvironmentId);

        if (version.Intent?.EntryFor(environmentRef) is not { } entry
            || (request.SlotName is { } asked ? entry.SlotNames.FirstOrDefault(slot => slot == SlotDefinition.NormaliseName(asked))
                : entry.SlotNames.FirstOrDefault()) is not { } slotName
            || await environments.GetAsync(request.EnvironmentId, cancellationToken) is not { } environment
            || await blueprints.GetVersionByIdAsync(version.BlueprintVersionRef.Id, cancellationToken) is not { } blueprint)
        {
            return null;
        }

        var environmentVersion = environment.EffectiveVersion;
        var instance = await instances.GetForSlotAsync(environment.Id, slotName, cancellationToken);
        var target = await InstanceTargetResolver.FindAsync(
            environment, environmentVersion, slotName, instance, blueprint.Tool, targets, blueprints, cancellationToken);
        var environmentBlueprintVersion = environmentVersion is not null
            ? await blueprints.GetVersionByIdAsync<EnvironmentBlueprintVersion>(environmentVersion.BlueprintVersionRef.Id, cancellationToken)
            : null;
        var subject = await PlacementContexts.BuildSubjectIdentityAsync(
            spec.SubjectRef.Type, spec.SubjectRef.Id, components, resources, cancellationToken);

        var context = ResolutionContexts.For(
            subject, environment, environmentVersion, slotName, instance, target, null, version.VersionTag, environmentBlueprintVersion,
            await DependencyOutputReader.ForAsync(
                spec.SubjectRef, environment.Id, slotName, components, resources, workloadInstances, cancellationToken));

        // The layers the place reads — the environment's over Common, and a slot's over that when a slot is asked —
        // stand where the version's values would, then the blueprint's own answers and defaults fill what they leave.
        // Each value is known by the layer it came from: what a layer writes is a new list, not the one above it.
        var common = version.InputValues;
        var environmentReads = InputLayering.Over(common, entry.InputOverrides, entry.EnvironmentRules);
        var reads = request.SlotName is null
            ? environmentReads
            : InputLayering.Over(environmentReads, entry.OverridesFor(slotName), entry.RulesFor(slotName));

        string LayerOf(InputValue value) =>
            !environmentReads.Any(other => ReferenceEquals(other, value)) ? "Slot"
            : common.Any(other => ReferenceEquals(other, value)) ? "Common"
            : "Environment";

        var supplied = InputResolver.Resolve(reads, context);
        var resolution = InputResolver.ResolveDeclared([.. blueprint.InputsAt(blueprint.OwnLevel)], context, supplied.Json);

        // A list merged over the one above is one value of the layer that merged it; its items' members are each still
        // some layer's — appended by it, or written in its item for that key — and are said as such (`ports[2].port`).
        var members = new List<LayeredValueDto>();
        var lists = entry.EnvironmentRules.Concat(request.SlotName is null ? [] : entry.RulesFor(slotName))
            .Where(rule => rule is { Mode: InputMergeMode.Merge, Key: not null })
            .Select(rule => rule.InputName)
            .Distinct(StringComparer.Ordinal);

        foreach (var list in lists)
        {
            var origins = Origins(list, [], common, environmentReads, entry.InputOverrides, KeyOf(entry.EnvironmentRules, list), "Environment");

            if (request.SlotName is not null)
                origins = Origins(list, origins, environmentReads, reads, entry.OverridesFor(slotName), KeyOf(entry.RulesFor(slotName), list), "Slot");

            if (InputLayering.WrittenAt(reads, list) is System.Text.Json.Nodes.JsonArray items)
            {
                for (var index = 0; index < items.Count && index < origins.Count; index++)
                {
                    foreach (var (member, value) in items[index] as System.Text.Json.Nodes.JsonObject ?? [])
                    {
                        members.Add(new LayeredValueDto(
                            origins[index].GetValueOrDefault(member, "Common"),
                            new InputValueDto($"{list}[{index}].{member}", Literal(value?.ToJsonString() ?? "null"))));
                    }
                }
            }
        }

        return new SpecVersionValuesDto(
            slotName,
            resolution.Json ?? "{}",
            [.. supplied.Unresolved, .. resolution.Unresolved],
            [.. reads.Select(value => new LayeredValueDto(LayerOf(value), Map(value))), .. members]);
    }

    private static string? KeyOf(IReadOnlyList<InputMergeRule> rules, string list) =>
        rules.FirstOrDefault(rule => rule.InputName == list && rule.Mode == InputMergeMode.Merge)?.Key;

    /// <summary>
    /// Which layer each member of each item of a merged list comes from, one merge further down. An item past the end
    /// of the list above belongs wholly to the merging layer. In an item that the layer matched by key, a member the
    /// layer writes is its own, and the other members keep the layer they had.
    /// </summary>
    private static List<Dictionary<string, string>> Origins(
        string list,
        List<Dictionary<string, string>> before,
        IReadOnlyList<InputValue> above,
        IReadOnlyList<InputValue> after,
        IReadOnlyList<InputValue> layer,
        string? key,
        string name)
    {
        var aboveItems = InputLayering.WrittenAt(above, list) as System.Text.Json.Nodes.JsonArray ?? [];
        var merged = InputLayering.WrittenAt(after, list) as System.Text.Json.Nodes.JsonArray ?? [];
        var written = (InputLayering.WrittenAt(layer, list) as System.Text.Json.Nodes.JsonArray ?? []).OfType<System.Text.Json.Nodes.JsonObject>().ToList();
        var origins = new List<Dictionary<string, string>>();

        for (var index = 0; index < merged.Count; index++)
        {
            var item = merged[index] as System.Text.Json.Nodes.JsonObject ?? [];
            var origin = index < before.Count ? new Dictionary<string, string>(before[index], StringComparer.Ordinal) : new Dictionary<string, string>(StringComparer.Ordinal);

            if (index >= aboveItems.Count)
            {
                foreach (var (member, _) in item)
                    origin[member] = name;
            }
            else if (key is not null && item[key] is { } wanted
                     && written.FirstOrDefault(own => System.Text.Json.Nodes.JsonNode.DeepEquals(own[key], wanted)) is { } own)
            {
                foreach (var (member, _) in own.Where(pair => pair.Key != key))
                    origin[member] = name;
            }

            origins.Add(origin);
        }

        return origins;
    }

    private static InputValueDto Map(InputValue value) => SpecVersionInputMapping.ToInputValueDto(value);

    private static ValueExpressionModel Literal(string json) => new LiteralExpressionModel(json, json);
}
