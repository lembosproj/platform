using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Tools.Execution;
using Lembos.Platform.Worker.Tools.Execution.Configuration;
using Lembos.Platform.Worker.Tools.Helm.Workflows;

namespace Lembos.Platform.Worker.Tools.Helm.Infrastructure;

/// <summary>
/// Prepares what Helm works from, out of the context an instance step group resolved: the release its chart is
/// installed as, and the namespace it lives in. The chart installs into the cluster that the slot's realisation says
/// exists (ADR012).
/// </summary>
internal sealed class HelmPreparer(ToolchainConfig toolchain) : IToolPreparer
{
    public BlueprintToolType ToolType => BlueprintToolType.Helm;

    public ToolPreparationReport Prepare(ToolPreparationContext work)
    {
        var request = work.Request;

        if (request.ToolContext is not IHelmContextFields context)
            return ToolPreparationReport.Refused("Nothing records a release for its chart. Ask for it again.");

        if (work.Target is not { } cluster)
        {
            return ToolPreparationReport.Refused(
                "Nothing records a cluster to install into. Ask for it again: what it works against is resolved before it "
                + "runs.");
        }

        // A chart installs into a cluster that already stands, and a slot's realisation is what says one does.
        if (work.SlotInstanceId is null)
        {
            return ToolPreparationReport.Refused(
                $"Slot '{request.SlotName}' of '{work.EnvironmentName}' has not been realised, so there is nowhere to "
                + "install into.");
        }

        return ToolPreparationReport.Prepared(new HelmWorkContext(
            request.Work,
            context.Release,
            context.Namespace,
            work.BlueprintName,
            work.ToolVersion ?? toolchain.HelmVersion,
            cluster.Id,
            work.Source,
            work.ValuesJson,
            Destroy: request.Destroy,
            IsPreview: request.IsPreview,
            DriftIgnores: work.Tool is IHelmToolDriftFields chart
                ? [.. chart.DriftIgnores.Select(ignore => new ObjectDriftIgnore(ignore.Kind, ignore.Name, ignore.Paths))]
                : null,
            Mark: request.Mark,
            Extractions: work.Extractions,
            Redeploys: request.Redeploys));
    }
}
