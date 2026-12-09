using System.Text.Json;
using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.SeedWork;
using Environment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Application.Delivery.Instances;

/// <summary>The status of a declared target, read against what its levels last produced.</summary>
public enum TargetGenerationStatus
{
    /// <summary>Made, and accepting work.</summary>
    Generated = 1,

    /// <summary>Every field resolves, but no target is in service. The next report makes the target.</summary>
    Pending = 2,

    /// <summary>The level that makes it has never completed a build.</summary>
    AwaitingBuild = 3,

    /// <summary>Built, but a field that the mapping reads was not produced, so the target was not made.</summary>
    Unresolved = 4
}

/// <summary>
/// Turns what a level of an environment blueprint built into the execution targets it says it generates.
/// </summary>
/// <remarks>
/// <b>Run when a level records what it built</b> (ADR011), because that is when both halves of a target's connection
/// exist. One half is the foundation's outputs, such as the cluster, read as <c>environment.outputs.*</c>. The other
/// half is the generating level's own outputs, read as <c>outputs.*</c>. For a slot-level target, these are the slot
/// level's outputs, such as its namespace. A rebuilt level publishes its outputs again, and the same target follows
/// them. Nothing is keyed on a provision, so a rebuild never makes a second target.
/// <para>
/// A field that cannot be read leaves the target unmade rather than half-made. A rollout would fail against a target
/// that lacks its endpoint, far from this code. The next build publishes what is missing and makes the target.
/// </para>
/// </remarks>
internal static class GeneratedTargetResolver
{
    /// <summary>What was made or updated, and what could not be, by field.</summary>
    internal sealed record Outcome(IReadOnlyList<ExecutionTarget> Materialised, IReadOnlyList<string> Unresolved);

    /// <param name="built">The level whose build was just recorded: the foundation, or the slot's own level.</param>
    internal static async ValueTask<Outcome> MaterialiseAsync(
        Environment environment,
        EnvironmentVersion version,
        SlotDefinition slot,
        SlotInstance instance,
        EnvironmentLevel built,
        IBlueprintReader blueprints,
        IExecutionTargetRepository targets,
        IEnvironmentInstanceReader instances,
        Guid? actorId,
        CancellationToken ct)
    {
        var blueprint = await blueprints.GetVersionByIdAsync<EnvironmentBlueprintVersion>(version.BlueprintVersionRef.Id, ct);

        if (blueprint is null || blueprint.GeneratesTargets.Count == 0)
            return new Outcome([], []);

        // What each level produced, as what stands on its instance: the foundation's, and the slot level's own — or,
        // where the blueprint has no slot level, the foundation's, which is then the whole of what the slot stands on.
        var environmentOutputs = Outputs((await instances.GetFoundationAsync(environment.Id, ct))?.Deployment);
        var slotOutputs = built == EnvironmentLevel.Slot ? Outputs(instance.Deployment) : environmentOutputs;

        // Which generations this build completes. A foundation target is made by the foundation's build. A slot-level
        // one by the slot's build — or, where the blueprint has no slot level, by the foundation's, which is then the
        // whole of what the slot stands on.
        var due = blueprint.GeneratesTargets.Where(generation => generation.Level switch
        {
            EnvironmentLevel.Foundation => built == EnvironmentLevel.Foundation,
            _ => built == EnvironmentLevel.Slot || !blueprint.HasSlotLevel
        }).ToList();

        if (due.Count == 0)
            return new Outcome([], []);

        var materialised = new List<ExecutionTarget>();
        var unresolved = new List<string>();

        foreach (var generation in due)
        {
            // Reached through the account it was built in.
            var parentRef = version.ExchangedThrough(slot, generation.Method)?.TargetRef;
            var parent = parentRef is null ? null : await targets.GetAsync(parentRef.Id, ct);

            if (parent is null)
            {
                unresolved.Add(parentRef is null
                    ? $"{generation.Type}: the slot names no target its {generation.Method} is exchanged from"
                    : $"{generation.Type}: the registered target {parentRef.Id} it was built in no longer exists");
                continue;
            }

            var slotScoped = generation.Level == EnvironmentLevel.Slot;

            var context = Context(
                environment, slotScoped ? slot : null, environmentOutputs,
                slotScoped ? slotOutputs : environmentOutputs);

            if (await UpsertAsync(
                    generation, context, environment, slotScoped ? slot.Name : null, parent,
                    environment.ToRef(), targets, actorId, unresolved, ct) is { } target)
            {
                materialised.Add(target);
            }
        }

        return new Outcome(materialised, unresolved);
    }

    private static TargetGenerationContext Context(
        Environment environment,
        SlotDefinition? slot,
        IReadOnlyDictionary<string, string> environmentOutputs,
        IReadOnlyDictionary<string, string> ownOutputs) =>
        new(environment.Name.Name,
            environment.Name.Namespace,
            environment.Name.ToString(),
            environment.Stage.Value,
            slot?.Name,
            slot?.Dimensions.ToDictionary(dimension => dimension.Key, dimension => dimension.Value, StringComparer.Ordinal)
                ?? new Dictionary<string, string>(StringComparer.Ordinal),
            environmentOutputs,
            ownOutputs);

    /// <summary>One generation, made or brought up to date — or left unmade, with the fields it lacked.</summary>
    private static async ValueTask<ExecutionTarget?> UpsertAsync(
        TargetGeneration generation,
        TargetGenerationContext context,
        Environment environment,
        string? slotName,
        ExecutionTarget parent,
        EntityRef generatedBy,
        IExecutionTargetRepository targets,
        Guid? actorId,
        List<string> unresolved,
        CancellationToken ct)
    {
        var (connection, missing) = generation.Connect(context, parent.Connection);

        if (connection is null)
        {
            unresolved.AddRange(missing.Select(field => $"{generation.Type}: {field}"));
            return null;
        }

        var existing = await targets.GetGeneratedAsync(
            generatedBy, environment.Id, slotName, generation.Type, parent.Id, ct);

        if (existing is not null)
        {
            existing.SyncGenerated(connection, actorId);
            targets.Update(existing);
            return existing;
        }

        var target = ExecutionTarget.Generate(
            NameFor(environment, slotName, generation.Type, generatedBy),
            generation.Method,
            connection,
            parent,
            generatedBy,
            environment.Id,
            slotName,
            environment.OwnerId,
            DescriptionFor(environment, slotName, parent, generatedBy),
            actorId);

        targets.Add(target);
        return target;
    }

    /// <summary>The status of one declared target, for one slot or for the foundation.</summary>
    internal sealed record GeneratedTargetReport(
        TargetGeneration Generation,
        string? SlotName,
        TargetGenerationStatus Status,
        ExecutionTarget? Target,
        IReadOnlyList<string> Unresolved);

    /// <summary>
    /// What each target that the environment blueprint declares would resolve to now, against what its levels last
    /// produced. This answers the question that a missing target leaves open.
    /// </summary>
    /// <remarks>
    /// <b>Worked out on read rather than recorded when a level reports.</b> The answer is a pure function of the
    /// blueprint, the recorded outputs and the targets that exist, and all of these are stored already. A copy written
    /// at report time would be a second answer, and it would be stale the moment a target was retired.
    /// </remarks>
    internal static async ValueTask<IReadOnlyList<GeneratedTargetReport>> DiagnoseAsync(
        Environment environment,
        IReadOnlyList<SlotInstance> instances,
        FoundationInstance? foundation,
        IBlueprintReader blueprints,
        IExecutionTargetReader targets,
        CancellationToken ct)
    {
        if (environment.EffectiveVersion is not { } version)
            return [];

        var blueprint = await blueprints.GetVersionByIdAsync<EnvironmentBlueprintVersion>(version.BlueprintVersionRef.Id, ct);

        if (blueprint is null || blueprint.GeneratesTargets.Count == 0)
            return [];

        var foundationBuilt = foundation?.Deployment;
        var environmentOutputs = Outputs(foundationBuilt);

        var existing = (await targets.GetGeneratedForEnvironmentAsync(environment.Id, ct))
            .Where(target => target.Generated!.GeneratedBy.Id == environment.Id)
            .ToList();

        var standing = instances
            .Where(instance => instance.Lifecycle is not (InstanceLifecycle.TearingDown
                or InstanceLifecycle.TornDown))
            .ToList();

        var diagnoses = new List<GeneratedTargetReport>();

        foreach (var generation in blueprint.GeneratesTargets)
        {
            if (generation.Level == EnvironmentLevel.Foundation)
            {
                diagnoses.Add(Diagnose(
                    generation, null, foundationBuilt,
                    Context(environment, null, environmentOutputs, environmentOutputs),
                    existing.FirstOrDefault(target => target.Type == generation.Type
                                                      && target.Generated!.SlotName is null)));
                continue;
            }

            foreach (var instance in standing)
            {
                if (version.FindSlot(instance.SlotName) is not { } slot)
                    continue;

                // What completes a slot-level target: the slot's own deployment, or — with no slot level — the
                // foundation's, which is then the whole of what the slot stands on.
                var completing = blueprint.HasSlotLevel ? instance.Deployment : foundationBuilt;

                diagnoses.Add(Diagnose(
                    generation, slot.Name, completing,
                    Context(environment, slot, environmentOutputs, blueprint.HasSlotLevel ? Outputs(completing) : environmentOutputs),
                    existing.FirstOrDefault(target => target.Type == generation.Type
                                                      && target.Generated!.SlotName == slot.Name)));
            }
        }

        return diagnoses;
    }

    private static GeneratedTargetReport Diagnose(
        TargetGeneration generation,
        string? slotName,
        Deployment? completing,
        TargetGenerationContext context,
        ExecutionTarget? target)
    {
        if (completing is null)
            return new GeneratedTargetReport(generation, slotName, TargetGenerationStatus.AwaitingBuild, target, []);

        var (_, unresolved) = generation.Resolve(context);

        if (unresolved.Count > 0)
            return new GeneratedTargetReport(generation, slotName, TargetGenerationStatus.Unresolved, target, unresolved);

        return new GeneratedTargetReport(
            generation, slotName,
            target is { IsAcceptingWork: true } ? TargetGenerationStatus.Generated : TargetGenerationStatus.Pending,
            target, []);
    }

    /// <summary>
    /// Removes a slot's generated targets with the slot. The slot's instance is gone, and so are the targets that it
    /// was reached through.
    /// </summary>
    internal static async ValueTask RemoveForSlotAsync(
        Guid environmentId,
        string slotName,
        IExecutionTargetRepository targets,
        Guid? actorId,
        CancellationToken ct)
    {
        foreach (var target in (await targets.GetGeneratedForEnvironmentAsync(environmentId, ct))
                 .Where(target => string.Equals(target.Generated!.SlotName, slotName, StringComparison.Ordinal)))
        {
            target.RemoveGenerated(actorId);
            targets.Remove(target);
        }
    }

    /// <summary>
    /// Removes the foundation's generated targets once that level has been destroyed. The cluster that every slot
    /// shared is gone.
    /// </summary>
    internal static async ValueTask RemoveForFoundationAsync(
        Guid environmentId,
        IExecutionTargetRepository targets,
        Guid? actorId,
        CancellationToken ct)
    {
        foreach (var target in (await targets.GetGeneratedForEnvironmentAsync(environmentId, ct))
                 .Where(target => target.Generated!.SlotName is null))
        {
            target.RemoveGenerated(actorId);
            targets.Remove(target);
        }
    }

    /// <summary>
    /// What the target is, in a sentence a reader reads under its name. Ids are left out: the environment is named, and
    /// a resource that generated it is linked from the target's page, so an id here only made the line unreadable.
    /// </summary>
    private static string DescriptionFor(
        Environment environment, string? slotName, ExecutionTarget parent, EntityRef generatedBy) =>
        (slotName, generatedBy.Type == Domain.Aggregates.Delivery.DeliveryEntityTypes.Environment) switch
        {
            (null, _) => $"Generated by {environment.Name}'s foundation, through {parent.Name}.",
            (_, true) => $"Generated in {environment.Name}'s slot '{slotName}', through {parent.Name}.",
            _ => $"Generated in {environment.Name}'s slot '{slotName}' by a {generatedBy.Type} placed there, through {parent.Name}."
        };

    /// <summary>
    /// A readable, stable name: the environment's name, then the slot's, then what the target is. For example
    /// <c>northwind/prod-eu-north-kubernetes</c>.
    /// </summary>
    private static QualifiedName NameFor(
        Environment environment, string? slotName, ExecutionTargetType type, EntityRef generatedBy)
    {
        var kind = type switch
        {
            ExecutionTargetType.KubernetesCluster => "kubernetes",
            _ => type.ToString().ToLowerInvariant()
        };

        // A resource's target carries a short mark of the resource, so two generators in one slot cannot
        // mint the same name.
        var by = generatedBy.Type == Domain.Aggregates.Delivery.DeliveryEntityTypes.Environment
            ? string.Empty
            : $"-{generatedBy.Id.ToString("N")[..8]}";

        var name = slotName is null
            ? $"{environment.Name.Name}-{kind}{by}"
            : $"{environment.Name.Name}-{slotName}-{kind}{by}";

        return QualifiedName.In(environment.Name.Namespace, name);
    }

    /// <summary>A deployment's outputs, by name, each value as the JSON it was recorded as.</summary>
    private static Dictionary<string, string> Outputs(Deployment? deployment)
    {
        var outputs = new Dictionary<string, string>(StringComparer.Ordinal);

        if (string.IsNullOrWhiteSpace(deployment?.Outputs))
            return outputs;

        try
        {
            using var document = JsonDocument.Parse(deployment.Outputs);

            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return outputs;

            foreach (var property in document.RootElement.EnumerateObject())
                outputs[property.Name] = property.Value.GetRawText();
        }
        catch (JsonException)
        {
            // Unreadable outputs produce nothing, which the caller reports as unresolved fields.
        }

        return outputs;
    }
}
