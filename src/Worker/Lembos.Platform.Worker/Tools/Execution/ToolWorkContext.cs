using System.Text.Json.Serialization;
using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Tools.Helm.Workflows;
using Lembos.Platform.Worker.Tools.Terraform.Workflows;

namespace Lembos.Platform.Worker.Tools.Execution;

/// <summary>
/// What preparation gathered for an instance step group's half, for its tool: one record per tool, each holding only
/// what that tool is handed (ADR012).
/// </summary>
/// <remarks>
/// <b>Each context answers for its own tool.</b> It names the queue of the fleet that has the binary, so the workflow
/// asks the context rather than branching on a tool's name. The record is polymorphic on the wire, where it crosses
/// Temporal as JSON. The discriminator says which record a payload is.
/// </remarks>
/// <param name="Work">What the work is done for, which its sessions and state access are issued to.</param>
/// <param name="IsPreview">
/// Whether the work only asks a question and never builds, as a draft version's preview or a drift check does. Such
/// work writes no state and fixes nothing in the cluster.
/// </param>
/// <param name="Destroy">Whether the work removes its instance rather than building it.</param>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "tool")]
[JsonDerivedType(typeof(TerraformWorkContext), "terraform")]
[JsonDerivedType(typeof(OpenTofuWorkContext), "opentofu")]
[JsonDerivedType(typeof(HelmWorkContext), "helm")]
public abstract record ToolWorkContext(ToolWork Work, bool IsPreview, bool Destroy)
{
    /// <summary>The tool this context is for, as the group's level names it.</summary>
    [JsonIgnore]
    internal abstract BlueprintToolType ToolType { get; }

    /// <summary>The queue the tool work is sent to: the fleet that has the binary.</summary>
    [JsonIgnore]
    public abstract string TaskQueue { get; }
}
