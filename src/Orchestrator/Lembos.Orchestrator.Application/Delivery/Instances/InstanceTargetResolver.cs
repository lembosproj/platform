using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.States;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Environment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Application.Delivery.Instances;

/// <summary>
/// What work at an instance reaches, resolved and loaded: the target its tool works against, and its module's
/// providers.
/// </summary>
/// <param name="Target">None for a module reaching nothing whose state the platform keeps.</param>
/// <param name="Level">The blueprint level the work applies, whose tool says what its context holds.</param>
internal sealed record InstanceTargetContext(ExecutionTarget? Target, IReadOnlyList<ProviderTarget> Providers, BlueprintTool Level)
{
    public EntityRef? TargetRef => Target?.ToRef();

    /// <summary>Where a module level keeps its state; null for a chart.</summary>
    public TerraformState? State => (Level as ModuleTool)?.State;

    /// <summary>
    /// What the tool works from (ADR012): a module's state at its subject's address and the
    /// providers it was given, or the release a chart is installed as.
    /// </summary>
    /// <param name="subjectName">The component's or resource's own name. Null for an environment's levels.</param>
    public ToolContext ContextFor(
        InstanceType instanceType,
        EntityRef subjectRef,
        Environment environment,
        string slotName,
        string? subjectName) =>
        Level is ModuleTool module
            ? ModuleContext.For(
                module,
                StateAddressResolver.AddressOf(instanceType, environment.Id, slotName.Trim().ToLowerInvariant(), subjectRef.Id),
                Providers)
            : HelmReleaseResolver.For(instanceType, subjectRef, subjectName, environment, slotName, Target);
}

/// <summary>
/// What a chart is installed as: the release's name and namespace, decided once, by the group's first step.
/// </summary>
/// <remarks>
/// Output mappings read <c>release.*</c> (ADR014), so the name is the Orchestrator's answer, and the group's first step
/// records it. Two places that name one release would be two places where the name could differ, and a subject renamed
/// between a plan and its apply would install a second release.
/// <para>
/// A component or a resource is installed under its own name. An environment's level is not a catalogue entry, so it
/// is installed under the environment's name. A slot's level is installed under the environment's name and the slot's
/// name, so two slots of one environment never install over each other. The namespace is the target's namespace. A
/// slot-level cluster target is one namespace of a cluster. A target that is a whole cluster names no namespace, so
/// the slot name is used instead.
/// </para>
/// </remarks>
internal static class HelmReleaseResolver
{
    internal static HelmContext For(
        InstanceType instanceType,
        EntityRef subjectRef,
        string? subjectName,
        Environment environment,
        string slotName,
        ExecutionTarget? target)
    {
        var slot = slotName.Trim().ToLowerInvariant();
        var name = instanceType switch
        {
            InstanceType.Foundation => environment.Name.Name,
            InstanceType.Slot => $"{environment.Name.Name}-{slot}",
            _ => subjectName ?? subjectRef.Id.ToString("N")
        };

        return new HelmContext(name, (target?.Connection as KubernetesClusterConnection)?.Namespace ?? slot);
    }
}

/// <summary>
/// Where work in a slot goes: the lookups that <see cref="ToolTargetResolver"/> decides over, and every target it
/// names, loaded and ready to take work (ADR011).
/// </summary>
/// <remarks>
/// <b>The worker does not guess a cluster from output names.</b> The level says which keys it needs, and the slot says
/// which targets answer them. The group's first step records each target, so the executor asks for a session on those
/// targets rather than working out a destination from what a slot published.
/// </remarks>
internal static class InstanceTargetResolver
{
    /// <summary>
    /// What work of <paramref name="level"/> reaches in <paramref name="slotName"/> of <paramref name="environment"/>,
    /// or a refusal that names what is missing.
    /// </summary>
    /// <param name="version">The version the work acts on. When it is null, the version in force is used.</param>
    /// <param name="instance">The slot's realisation, whose binding wins over what the version names.</param>
    internal static async ValueTask<InstanceTargetContext> ResolveAsync(
        Environment environment,
        EnvironmentVersion? version,
        string slotName,
        SlotInstance? instance,
        BlueprintTool level,
        IExecutionTargetReader targets,
        IBlueprintReader blueprints,
        CancellationToken ct)
    {
        version ??= environment.EffectiveVersion
                    ?? throw new OrchestratorDomainException($"'{environment.Name}' has no version in force.");

        var slot = version.FindSlot(slotName)
            ?? throw new OrchestratorDomainException(
                $"Version '{version.VersionTag}' of '{environment.Name}' declares no slot '{slotName}'.");

        var resolution = await ResolveAsync(environment, version, slot, instance, level, targets, blueprints, ct);

        if (resolution.IsRefused)
            throw new OrchestratorDomainException(resolution.Refusal!);

        var target = resolution.Target is { } reference
            ? await LoadAsync(reference, level.Type.ToString(), slot, environment, targets, ct)
            : null;

        foreach (var provider in resolution.Providers.Where(provider => provider.TargetRef != resolution.Target))
            await LoadAsync(provider.TargetRef, provider.ToString(), slot, environment, targets, ct);

        return new InstanceTargetContext(target, resolution.Providers, level);
    }

    /// <summary>
    /// The target that work of <paramref name="level"/> would go into, so a preview reads <c>target.*</c> as the work
    /// will. Null where the work would be refused, and the work then reports that refusal.
    /// </summary>
    internal static async ValueTask<ExecutionTarget?> FindAsync(
        Environment environment,
        EnvironmentVersion? version,
        string slotName,
        SlotInstance? instance,
        BlueprintTool level,
        IExecutionTargetReader targets,
        IBlueprintReader blueprints,
        CancellationToken ct)
    {
        if (version?.FindSlot(slotName) is not { } slot)
            return null;

        var resolution = await ResolveAsync(environment, version, slot, instance, level, targets, blueprints, ct);

        return resolution.Target is { } reference ? await targets.GetAsync(reference.Id, ct) : null;
    }

    /// <summary>
    /// Refuses Terraform work whose state would move away from where the subject's current deployment at this level
    /// was built (<see cref="StateMoveCheck"/>).
    /// </summary>
    internal static async ValueTask EnsureStateStaysAsync(
        IWorkloadInstanceReader workloads,
        IEnvironmentInstanceReader environments,
        InstanceType instanceType,
        EntityRef subjectRef,
        Guid environmentId,
        string slotName,
        BlueprintToolType tool,
        InstanceTargetContext reach,
        string subject,
        CancellationToken ct)
    {
        if (!tool.IsModuleTool())
            return;

        // What stands is the instance's to say: the deployment it holds, whatever made it.
        var standing = (await InstanceDeploymentRecorder.OfAsync(
            instanceType, subjectRef, environmentId, slotName, workloads, environments, ct))?.Deployment;

        StateMoveCheck.EnsureStays(standing, tool, reach.State, reach.TargetRef, subject);
    }

    /// <inheritdoc cref="EnsureStateStaysAsync"/>
    /// <param name="at">The instance the work acts on, where the caller already holds it.</param>
    internal static void EnsureStateStays(Instance? at, BlueprintToolType tool, InstanceTargetContext reach, string subject) =>
        StateMoveCheck.EnsureStays(at?.Deployment, tool, reach.State, reach.TargetRef, subject);

    /// <summary>
    /// Whether the blueprint version that <paramref name="version"/> is built from generates its slots' cluster.
    /// </summary>
    internal static async ValueTask<bool> BuildsClusterAsync(
        EnvironmentVersion version,
        IBlueprintReader blueprints,
        CancellationToken ct) =>
        await blueprints.GetVersionByIdAsync<EnvironmentBlueprintVersion>(version.BlueprintVersionRef.Id, ct) is { } blueprint
        && blueprint.Generates(ExecutionTargetType.KubernetesCluster);

    /// <summary>What <paramref name="environment"/>'s blueprint generated, flattened for the resolver.</summary>
    internal static async ValueTask<IReadOnlyList<GeneratedTarget>> GeneratedAsync(
        Environment environment,
        IExecutionTargetReader targets,
        CancellationToken ct) =>
    [
        .. (await targets.GetGeneratedForEnvironmentAsync(environment.Id, ct))
            .Select(target => new GeneratedTarget(
                target.ToRef(), target.Type, target.Generated!.SlotName, target.Generated.Parent, target.Method))
    ];

    private static async ValueTask<ToolTargetResolution> ResolveAsync(
        Environment environment,
        EnvironmentVersion version,
        SlotDefinition slot,
        SlotInstance? instance,
        BlueprintTool level,
        IExecutionTargetReader targets,
        IBlueprintReader blueprints,
        CancellationToken ct)
    {
        var named = version.EffectiveTargetsFor(slot);

        return ToolTargetResolver.Resolve(
            environment.Name.ToString(), slot, instance?.Reaching(named) ?? named, level,
            await BuildsClusterAsync(version, blueprints, ct),
            await GeneratedAsync(environment, targets, ct));
    }

    /// <summary>
    /// A target the work reaches. It is refused when it is gone or takes no work. <paramref name="what"/> names what
    /// the target is reached for.
    /// </summary>
    private static async ValueTask<ExecutionTarget> LoadAsync(
        EntityRef reference,
        string what,
        SlotDefinition slot,
        Environment environment,
        IExecutionTargetReader targets,
        CancellationToken ct)
    {
        var target = await targets.GetAsync(reference.Id, ct)
            ?? throw new OrchestratorDomainException(
                $"The execution target slot '{slot.Name}' of '{environment.Name}' reaches for {what} no longer exists.");

        return target.IsAcceptingWork
            ? target
            : throw new OrchestratorDomainException(
                $"Slot '{slot.Name}' of '{environment.Name}' reaches '{target.Name}' for {what}, which is {target.Status}.");
    }
}
