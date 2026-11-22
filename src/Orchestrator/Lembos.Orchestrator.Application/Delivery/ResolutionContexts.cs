using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Artifacts;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.SeedWork;
using DeliveryEnvironment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Application.Delivery;

/// <summary>
/// The facts a value may read, gathered in one way for both a placement that resolves its spec's values and a group
/// that resolves its blueprint's values.
/// </summary>
/// <remarks>
/// One builder serves both, with the rules a group runs with. With two builders, a placement and a group could
/// disagree on a target and on whether it supports workload identity. One spec would then resolve one way when it was
/// applied and another way when it ran.
/// </remarks>
internal static class ResolutionContexts
{
    /// <param name="subject">The component or resource. Null for one of an environment's levels.</param>
    /// <param name="version">
    /// The environment version the values resolve against. This is a group's pinned version, else the version in force.
    /// </param>
    /// <param name="instance">The slot's realisation, whose levels published what is built on them.</param>
    /// <param name="environmentBlueprintVersion">
    /// The environment blueprint version that <paramref name="version"/> pins. Its fallbacks answer the names that
    /// nothing else answers.
    /// </param>
    /// <param name="dependencyOutputs">
    /// What the subject's dependencies publish here (<see cref="DependencyOutputReader"/>). None for an environment's
    /// levels.
    /// </param>
    internal static ResolutionContext For(
        SubjectIdentity? subject,
        DeliveryEnvironment environment,
        EnvironmentVersion? version,
        string slotName,
        SlotInstance? instance,
        ExecutionTarget? target,
        Artifact? artifact,
        string? specVersionTag,
        EnvironmentBlueprintVersion? environmentBlueprintVersion,
        IReadOnlyDictionary<EntityRef, IReadOnlyDictionary<string, string>>? dependencyOutputs = null)
    {
        var slot = version?.FindSlot(slotName);

        var dimensions = slot?.Dimensions.ToDictionary(
                dimension => dimension.Key, dimension => dimension.Value, StringComparer.Ordinal)
            ?? new Dictionary<string, string>(StringComparer.Ordinal);

        // Declared first, then what the slot's realisation produced — the content-versus-observation split
        // (ADR014), with the realisation winning because it is what actually exists.
        var outputs = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var output in version?.DeclaredOutputs ?? [])
            outputs[output.Name] = output.Json;

        foreach (var output in slot?.OutputOverrides ?? [])
            outputs[output.Name] = output.Json;

        foreach (var output in instance?.RealizationOutputs ?? [])
            outputs[output.Name] = output.Json;

        // Last, and only where nothing above answered: a fallback keeps a name a landing zone stopped publishing
        // resolving for readers written before it did (ADR014). Read against what was published, never against
        // another fallback, so one cannot chain through a second.
        var published = new Dictionary<string, string>(outputs, StringComparer.Ordinal);

        foreach (var fallback in environmentBlueprintVersion?.OutputFallbacks ?? [])
        {
            if (!outputs.ContainsKey(fallback.Name) && fallback.Answer(published) is { } answer)
                outputs[fallback.Name] = answer;
        }

        return new ResolutionContext
        {
            Subject = subject,
            Environment = new EnvironmentIdentity(
                environment.Name.Name,
                environment.Name.Namespace,
                environment.Name.ToString(),
                environment.Type.ToString(),
                environment.Stage.Value),
            SlotName = slotName,
            SlotDimensions = dimensions,
            Target = target is null
                ? null
                : new TargetIdentity(
                    target.Name.ToString(),
                    target.Provider,
                    target.Type.ToString(),
                    // A property of the environment rather than of what it builds: an emulator creates a
                    // cluster and publishes no OIDC issuer, which nothing downstream can work out for itself.
                    SupportsWorkloadIdentity: !target.Connection.IsEmulated),
            SpecVersionTag = specVersionTag,
            Artifact = artifact is null
                ? null
                : new ArtifactIdentity(artifact.Repository, artifact.Tag, artifact.Digest),
            EnvironmentOutputs = outputs,
            DependencyOutputs = dependencyOutputs ?? new Dictionary<EntityRef, IReadOnlyDictionary<string, string>>()
        };
    }
}
