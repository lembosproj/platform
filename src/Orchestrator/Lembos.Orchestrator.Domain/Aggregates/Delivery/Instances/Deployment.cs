using System.Text.Json;
using System.Text.Json.Nodes;
using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;

/// <summary>
/// What one completed apply left standing at an instance (ADR005): what made it, what it was built from, what it
/// published, and — once it no longer stands — how it ended and what ended it.
/// </summary>
/// <remarks>Not "build": a build is a component's artifact, which a deployment may carry.</remarks>
/// <param name="MadeBy">What made it: a workflow's group execution.</param>
/// <param name="ToolType">The tool that made it. The same tool takes it away, because its state is that tool's.</param>
/// <param name="ExecutionTargetRef">The target the tool ran against; null when it ran against none.</param>
/// <param name="ArtifactRef">The build a component's deployment runs; null for anything else.</param>
/// <param name="SpecVersionRef">The spec version a workload's deployment was made from.</param>
/// <param name="EnvironmentVersionRef">The environment version an environment level's deployment was made from.</param>
/// <param name="Outputs">What it published, as its tool reported it; null when it published nothing.</param>
/// <param name="Ending">How it ended; null while it stands.</param>
/// <param name="EndedBy">
/// The group execution whose finishing ended it: the deployment after it, a rollback or a teardown.
/// </param>
/// <param name="InputsJson">
/// The values its module was applied with, as one JSON object by name. An instance's current inputs are compared
/// against them. Null for a deployment made before they were kept.
/// </param>
/// <param name="OutputTypes">
/// Each output's type by name, as JSON Schema, as its tool reported it with the value. For a module they come from the
/// tool, since an output block declares none. They are never written onto the version it was made from, which is
/// published and does not change. The instance's page reads them, and a later draft's import offers them (ADR018). Null
/// when the tool reports none, as a chart does.
/// </param>
public sealed record Deployment(
    EntityRef MadeBy,
    DateTimeOffset DeployedAt,
    EntityRef BlueprintVersionRef,
    BlueprintToolType ToolType,
    ToolContext ToolContext,
    EntityRef? ExecutionTargetRef,
    EntityRef? ArtifactRef,
    EntityRef? SpecVersionRef,
    EntityRef? EnvironmentVersionRef,
    string? Outputs,
    IReadOnlyList<string>? SensitiveOutputNames,
    DeploymentEnding? Ending = null,
    DateTimeOffset? EndedAt = null,
    EntityRef? EndedBy = null,
    string? InputsJson = null,
    IReadOnlyDictionary<string, string>? OutputTypes = null)
{
    public bool Stands => Ending is null;

    /// <summary>
    /// The outputs it published that are web addresses: a string that is an absolute http or https address, such as a
    /// service's <c>url</c>, by its output's name. A sensitive output is never one, whatever it holds. The one named
    /// <c>url</c> comes first, as the address; the others follow by name.
    /// </summary>
    /// <remarks>
    /// Read from the value rather than from a name, so any blueprint's address is one without a convention to learn. A
    /// bare host is not one: how it is reached from outside is the environment's to say.
    /// </remarks>
    public IReadOnlyList<(string Name, string Url)> Addresses()
    {
        if (string.IsNullOrWhiteSpace(Outputs))
            return [];

        try
        {
            return JsonNode.Parse(Outputs) is JsonObject outputs
                ? [
                    .. outputs
                        .Where(output => !(SensitiveOutputNames?.Contains(output.Key) ?? false))
                        .Select(output => (output.Key, Value: output.Value is JsonValue value
                            && value.TryGetValue<string>(out var text) ? text : null))
                        .Where(output => Uri.TryCreate(output.Value, UriKind.Absolute, out var address)
                            && (address.Scheme == Uri.UriSchemeHttp || address.Scheme == Uri.UriSchemeHttps))
                        .Select(output => (output.Key, output.Value!))
                        .OrderBy(output => output.Key != "url")
                        .ThenBy(output => output.Key, StringComparer.Ordinal)
                ]
                : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>
    /// Whether a rollback may return to it: it ran a build, and a later deployment replaced it. One that was rolled
    /// back, taken away or still stands cannot be returned to (ADR012).
    /// </summary>
    public bool CanBeReturnedTo => Ending == DeploymentEnding.Replaced && ArtifactRef is not null;

    internal Deployment EndedWith(DeploymentEnding ending, EntityRef endedBy, DateTimeOffset at) =>
        this with { Ending = ending, EndedAt = at, EndedBy = endedBy };
}
