using System.Text.Json.Nodes;
using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Resources;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Artifacts;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;

namespace Lembos.Orchestrator.Application.Delivery.Instances;

/// <summary>
/// What an instance's module is called with, resolved by the Orchestrator.
/// </summary>
/// <param name="ValuesJson">
/// The module's inputs, as one JSON object. The blueprint's declared values are laid over the spec's values. For an
/// environment's levels, they are laid over what the environment version supplies instead.
/// </param>
/// <param name="OutputNames">
/// The outputs the module itself publishes at this level, which a Terraform root re-exports.
/// </param>
/// <param name="Unresolved">
/// References that name something this work does not have yet, such as a dependency that is not built or an output
/// that is not published. Their parameters are left out, so the module reports them as missing.
/// </param>
/// <param name="Extractions">
/// The objects that a chart's extract outputs read, each with its name worked out. The status step reads them from the
/// cluster once the chart's tests have passed. Empty for a module, and for a chart that reads no objects.
/// </param>
/// <remarks>
/// The release that a chart is installed as is not among these inputs. It is in the tool's context
/// (<c>HelmContext</c>).
/// </remarks>
public sealed record InstanceInputsModel(
    string ValuesJson,
    IReadOnlyList<string> OutputNames,
    IReadOnlyList<string> Unresolved,
    IReadOnlyList<OutputExtractionModel> Extractions);

/// <summary>One object that an extract output reads, with its name worked out, and the field to walk in it.</summary>
/// <param name="Output">The extract output it is for.</param>
/// <param name="Path">
/// The field as a JSONPath, for a person to read. The Worker walks <paramref name="Segments"/>.
/// </param>
public sealed record OutputExtractionModel(
    string Output,
    string ApiVersion,
    string Kind,
    string Name,
    string Path,
    IReadOnlyList<ObjectPathSegmentModel> Segments);

/// <summary>One step of a field's path: a member by name, or a list item by index.</summary>
public sealed record ObjectPathSegmentModel(string? Member, int? Index);

/// <summary>
/// Resolves an instance's module inputs. This is the only place where the value vocabulary is resolved (ADR014).
/// </summary>
/// <remarks>
/// <para>
/// The vocabulary belongs to the platform, which publishes it as a promise (ADR014). So the platform resolves it
/// where it is defined, and the Worker asks for the result.
/// </para>
/// <para>
/// It reads its facts through readers only: the work's pinned environment version, its slot and the slot's
/// realisation, its execution target, the blueprint level it builds, its subject, the build it ships, and the spec
/// version it realises.
/// </para>
/// </remarks>
internal sealed class InstanceInputResolver(
    IEnvironmentReader environments,
    IEnvironmentInstanceReader environmentInstances,
    IExecutionTargetReader targets,
    IBlueprintReader blueprints,
    IComponentReader components,
    IResourceReader resources,
    IArtifactReader artifacts,
    IInstanceSpecReader specs,
    IWorkloadInstanceReader workloadInstances)
{
    internal async ValueTask<InstanceInputsModel> ForAsync(InstanceFacts work, CancellationToken ct) =>
        (await ResolveAsync(work, ct)).Inputs;

    /// <summary>
    /// What an instance step group's release published, read from the output mappings that its blueprint level
    /// declares. Null when the level declares none.
    /// </summary>
    /// <remarks>
    /// The outputs are read with the values the place is called with now. The group held its place from the plan to
    /// the install, so nothing in Lembos changed those values in between.
    /// </remarks>
    /// <param name="extracted">
    /// What the status step read from the cluster for the level's extract outputs, as one JSON object. Only the names
    /// that the level declares as extract outputs are kept.
    /// </param>
    internal async ValueTask<InputResolution?> OutputsAsync(InstanceFacts work, CancellationToken ct, string? extracted = null)
    {
        var resolved = await ResolveAsync(work, ct);

        if (!resolved.Outputs.Any(output => output.Source.IsReadAfterApply))
            return null;

        var mapped = InputResolver.ResolveOutputs(
            resolved.Outputs,
            resolved.Context with
            {
                // What the tool was called with, over the defaults the chart filled the rest with.
                ValuesJson = InputResolver.LaidOverDefaults(
                    resolved.Inputs.ValuesJson,
                    resolved.Declared.Select(input => (input.Name, input.DeclaredDefault)))
            });

        return WithExtracted(mapped, resolved.Outputs, extracted);
    }

    /// <summary>
    /// The mapped outputs, with what the status step read from the cluster added beside them. Only the names that the
    /// level declares as extract outputs are added, so a step cannot publish an output its blueprint never promised.
    /// </summary>
    private static InputResolution WithExtracted(InputResolution mapped, IReadOnlyList<OutputDefinition> outputs, string? extracted)
    {
        var extractable = outputs.Where(output => output.Source is ExtractOutput).Select(output => output.Name)
            .ToHashSet(StringComparer.Ordinal);

        if (extractable.Count == 0 || string.IsNullOrWhiteSpace(extracted) || JsonNode.Parse(extracted) is not JsonObject read)
            return mapped;

        var merged = (mapped.Json is { } json ? JsonNode.Parse(json) as JsonObject : null) ?? [];

        foreach (var (name, value) in read)
        {
            if (extractable.Contains(name) && value is not null)
                merged[name] = value.DeepClone();
        }

        return mapped with { Json = ResolvedInputs.Canonical(merged.ToJsonString()) };
    }

    /// <summary>The inputs, with the context they came from, and the level's outputs and declared inputs.</summary>
    private sealed record Resolved(
        InstanceInputsModel Inputs,
        ResolutionContext Context,
        IReadOnlyList<OutputDefinition> Outputs,
        IReadOnlyList<InputDefinition> Declared);

    private async ValueTask<Resolved> ResolveAsync(InstanceFacts work, CancellationToken ct)
    {
        var environment = await environments.GetAsync(work.EnvironmentRef.Id, ct)
            ?? throw new NotFoundException("Environment", work.EnvironmentRef.Id);

        // The version the work acts on: the one it was pinned to where it records one, else the one in force — the
        // same choice the Worker's preparation makes.
        var version = work.EnvironmentVersionRef is { } pinned
            ? environment.FindVersion(pinned.Id)
            : environment.EffectiveVersion;

        var slot = version?.FindSlot(work.SlotName);
        var instance = await environmentInstances.GetForSlotAsync(environment.Id, work.SlotName, ct);

        var target = work.ExecutionTargetRef is { } targetRef ? await targets.GetAsync(targetRef.Id, ct) : null;

        var blueprintVersion = await blueprints.GetVersionByIdAsync(work.BlueprintVersionRef.Id, ct)
            ?? throw new NotFoundException("BlueprintVersion", work.BlueprintVersionRef.Id);

        // A slot's work builds the environment blueprint's slot level, and a foundation's its foundation; a workload's
        // version has no levels.
        EnvironmentLevel? level = blueprintVersion switch
        {
            EnvironmentBlueprintVersion { HasSlotLevel: true } when work.InstanceType == InstanceType.Slot => EnvironmentLevel.Slot,
            EnvironmentBlueprintVersion => EnvironmentLevel.Foundation,
            _ => null
        };

        var inputs = blueprintVersion.InputsAt(level).ToList();
        var outputs = blueprintVersion.OutputsAt(level).ToList();


        var subject = work.IsPlaced
            ? await PlacementContexts.BuildSubjectIdentityAsync(
                work.SubjectRef.Type, work.SubjectRef.Id, components, resources, ct)
            : null;

        var artifact = work.ArtifactRef is { } artifactRef ? await artifacts.GetAsync(artifactRef.Id, ct) : null;

        var specVersionTag = work.SpecVersionRef is { } specVersionRef
            ? (await specs.GetVersionByIdAsync(specVersionRef.Id, ct))?.VersionTag
            : null;

        // What the spec version came to at this placement, which the blueprint's declared values lay over.
        var specValues = work.IsPlaced
            ? (await workloadInstances.GetByKeyAsync(work.SubjectRef, environment.Id, work.SlotName, ct))
                ?.Desired.InputsJson
            : null;

        // The release the group's first step recorded (ADR012).
        var release = work.ToolContext is HelmContext helm ? new ReleaseIdentity(helm.Release, helm.Namespace) : null;

        // A resource's teardown whose retention asks for a snapshot first: the blueprint reads it and takes one.
        var snapshot = work is { Operation: InstanceOperation.Destroy, InstanceType: InstanceType.Resource, SpecVersionRef: { } placedBy }
                       && (await specs.GetVersionByIdAsync(placedBy.Id, ct))?.Retention is { SnapshotBeforeDecommission: true };

        var environmentBlueprintVersion = version is null ? null
            : blueprintVersion as EnvironmentBlueprintVersion is { } built && built.Id == version.BlueprintVersionRef.Id ? built
            : await blueprints.GetVersionByIdAsync<EnvironmentBlueprintVersion>(version.BlueprintVersionRef.Id, ct);

        var gathered = ResolutionContexts.For(
            subject, environment, version, work.SlotName, instance, target, artifact, specVersionTag, environmentBlueprintVersion);

        // The id and type the Worker stamps through the providers that take tags for every resource (ADR005).
        var mark = work.InstanceRef is { } instanceRef
            ? new InstanceMarkIdentity(instanceRef.Id, work.InstanceType.ToString().ToLowerInvariant())
            : null;

        var context = gathered with { Release = release, SnapshotBeforeDestroy = snapshot, Mark = mark };

        if (work.InstanceType is InstanceType.Foundation || (work.InstanceType is InstanceType.Slot && level == EnvironmentLevel.Foundation))
            context = context.ForFoundation();

        // An environment's levels have no spec: what the environment version supplies stands in its place,
        // the version's values for the foundation and the slot's for the slot level. Resolved against the
        // same context, because a value written there may read it as a spec's can.
        var supplied = work.IsPlaced
            ? InputResolution.Nothing
            : InputResolver.Resolve(
                (level == EnvironmentLevel.Slot ? slot?.InputValues : version?.InputValues) ?? [], context);

        var resolution = InputResolver.ResolveDeclared(inputs, context, specValues ?? supplied.Json);
        var (extractions, unextracted) = InputResolver.ResolveExtractions(outputs, context);

        return new Resolved(
            new InstanceInputsModel(
                resolution.Json ?? "{}",
                // Only what the module publishes itself: a declared output is the environment's answer and a mapped
                // one the platform's reading, and a root re-exporting either names an attribute the module lacks.
                [.. outputs.Where(output => output.Source is OwnOutput).Select(output => output.Name)],
                [.. supplied.Unresolved, .. resolution.Unresolved, .. unextracted],
                [
                    .. extractions.Select(extraction => new OutputExtractionModel(
                        extraction.Output,
                        extraction.ApiVersion,
                        extraction.Kind,
                        extraction.Name,
                        extraction.Path.ToString(),
                        [.. extraction.Path.Segments.Select(segment => new ObjectPathSegmentModel(segment.Member, segment.Index))]))
                ]),
            context,
            outputs,
            inputs);
    }
}

