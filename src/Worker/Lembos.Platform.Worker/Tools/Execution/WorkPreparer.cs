using Lembos.Orchestrator.GraphQL.Client.Internal;
using StrawberryShake;

namespace Lembos.Platform.Worker.Tools.Execution;

/// <summary>
/// Reads what a tool's work points at: its slot, its target, the level it applies and what it is called with. It
/// decides whether the work can go ahead, and has its tool's preparer make what the tool works from (ADR012).
/// </summary>
/// <remarks>
/// <b>What the group was asked for with</b> is read by its executor from the group's layout and its first step's
/// report (<see cref="ToolWorkRequest"/>). This class reads what that points at.
/// <para>
/// One pass rather than several reads, because the parts constrain each other. The work chooses the module or chart,
/// its level chooses the target, recorded when the work was asked for, and all of them together choose the values. If
/// they were read separately, a change could fall between the reads, and a workflow could act on a combination that
/// never existed.
/// </para>
/// </remarks>
/// <param name="preparers">
/// One per tool, each making what its tool works from beside the executor that carries it out.
/// </param>
internal sealed class WorkPreparer(
    IOrchestratorInternalClient orchestrator,
    IEnumerable<IToolPreparer> preparers,
    ILogger<WorkPreparer> logger)
{
    /// <param name="inputs">
    /// What the work is called with. It is read last, once nothing else has refused the work. Null when the work no
    /// longer exists.
    /// </param>
    public async Task<ToolPreparationReport> PrepareAsync(
        ToolWorkRequest request,
        Func<CancellationToken, Task<WorkInputs?>> inputs,
        CancellationToken ct)
    {
        var environmentResult = await orchestrator.GetEnvironmentForToolWork.ExecuteAsync(request.EnvironmentId, ct);
        environmentResult.EnsureNoErrors();

        var environment = environmentResult.Data?.Environment;

        // The version the work acts on: the one it was pinned to where it records one — a preview names a draft,
        // deliberately not in force, and an environment's level names the one in force when it was asked for. Acting on
        // whatever is in force *now* would let a publish during the work change what it builds while it reports having
        // built what it was planned for. Work that names none — a rollout or a resource — reads the version in force.
        var version = request.EnvironmentVersionId is { } pinned
            ? environment?.Versions.FirstOrDefault(candidate => candidate.Id == pinned)
                as IEnvironmentVersionForToolWork
            : environment?.EffectiveVersion;

        if (environment is null || version is null)
        {
            return ToolPreparationReport.Refused(
                request.EnvironmentVersionId is null
                    ? "This environment has no published version, so nothing says where it runs."
                    : "The environment version it was asked for with no longer exists.");
        }

        // The slot's realisation. Matched by name rather than taken from what the work acts on, so it is the same
        // lookup for every subject: an environment level's subject is already the instance, but a rollout's and a
        // resource's is what they realise, and only this finds the instance for all of them.
        var instance = environment.Instances.FirstOrDefault(candidate =>
            string.Equals(candidate.SlotName, request.SlotName, StringComparison.Ordinal));

        // Where it goes: the target its level runs under, resolved before it ran (ADR011) — the account a module keeps
        // its state in or reaches first, the cluster a chart installs into. Whether work may go nowhere is its tool's
        // to say: only a module reaching nothing whose state the platform keeps can.
        IGetExecutionTargetForToolWork_ExecutionTarget? target = null;

        if (request.ExecutionTargetId is { } recorded)
        {
            var targetResult = await orchestrator.GetExecutionTargetForToolWork.ExecuteAsync(recorded, ct);
            targetResult.EnsureNoErrors();

            target = targetResult.Data?.ExecutionTarget;

            if (target is null)
                return ToolPreparationReport.Refused($"Execution target '{recorded}' no longer exists.");

            // Separated from "does not exist" because they need different fixes: a draining target means wait or add
            // capacity, while a missing one means the slot has to be republished somewhere else.
            if (!target.IsAcceptingWork)
            {
                return ToolPreparationReport.Refused(
                    $"Execution target '{target.QualifiedName}' is {target.Status} and is not accepting work.");
            }
        }

        if (await orchestrator.ReadVersionAsync(request.BlueprintVersionId, ct)
            is not var (blueprint, blueprintVersion))
        {
            return ToolPreparationReport.Refused($"Blueprint version '{request.BlueprintVersionId}' no longer exists.");
        }

        if (BlueprintTools.At(blueprintVersion, request.SlotLevel) is not { } level)
        {
            return ToolPreparationReport.Refused(
                $"'{blueprint.Name}@{blueprintVersion.VersionTag}' has no slot level, so a slot has nothing of its own to "
                + "build.");
        }

        if (BlueprintTools.SourceAt(blueprintVersion, request.SlotLevel) is not { } source)
            return ToolPreparationReport.Refused("This blueprint version names no artifact to run.");

        // The tool was recorded from this very level when the work was asked for, and a published version is immutable
        // — so a disagreement means the module or chart was edited under a reference meant to be fixed.
        if (level.Type != request.Tool)
        {
            return ToolPreparationReport.Refused(
                $"'{blueprint.Name}@{blueprintVersion.VersionTag}' is run by {level.Type}, but it was asked for with "
                + $"{request.Tool}. Ask for it again.");
        }

        // The slot's region, then the state bucket's — and for an account named in neither, its partition's own, so a
        // GovCloud account is never asked about in a commercial region.
        var region = Dimension(version, request.SlotName, "region") ?? (target as IToolWorkStateBucketFields)?.StateBucket?.Region
            ?? (target as IAccountConnectionFields)?.DefaultRegion;

        // What the module is called with. Resolved by the Orchestrator, which defines the vocabulary its values are
        // written in (ADR014) — this fleet used to answer it itself, from a copy that could drift.
        if (await inputs(ct) is not { } values)
        {
            return ToolPreparationReport.Refused(
                $"Nothing is left to call its module with: {request.Work} no longer exists.");
        }

        // Not a refusal: a value not available yet is left out, and the module names it if it needs it.
        if (values.Unresolved.Count > 0)
        {
            logger.LogInformation(
                "{Work} prepared with unresolved references: {References}.",
                request.Work, string.Join(", ", values.Unresolved));
        }

        // The rest is the tool's: what it works from, made out of what the work recorded of its context.
        if (preparers.FirstOrDefault(preparer => preparer.ToolType == request.Tool) is not { } tool)
            return ToolPreparationReport.Refused($"Nothing in this fleet runs {request.Tool}.");

        return tool.Prepare(new ToolPreparationContext(
            request,
            environment.QualifiedName,
            instance?.Id,
            target,
            blueprint.Name,
            level.Version,
            source,
            region,
            values.ValuesJson,
            values.OutputNames,
            level,
            values.Extractions));
    }

    private static string? Dimension(IEnvironmentVersionForToolWork version, string slotName, string key) =>
        version.Slots
            .FirstOrDefault(slot => string.Equals(slot.Name, slotName, StringComparison.Ordinal))?
            .Dimensions?.FirstOrDefault(dimension => string.Equals(dimension.Key, key, StringComparison.OrdinalIgnoreCase))?
            .Value;
}
