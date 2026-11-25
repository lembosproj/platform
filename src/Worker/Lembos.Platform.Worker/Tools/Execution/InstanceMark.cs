using Lembos.Orchestrator.GraphQL.Client.Internal;

namespace Lembos.Platform.Worker.Tools.Execution;

/// <summary>
/// What marks everything that an instance's work installs as that instance's (ADR005). Each object that a chart's
/// release installs carries the labels <c>lembos.dev/instance</c> and <c>lembos.dev/instance-type</c>. Each AWS
/// resource that a module makes carries the tags <c>lembos:instance</c> and <c>lembos:instance-type</c>. Each Google
/// resource carries the labels <c>lembos-instance</c> and <c>lembos-instance-type</c>. Each Azure resource that
/// <c>azapi</c> makes carries tags with the same names.
/// </summary>
/// <remarks>
/// <para>
/// <b>The instance's id and its type, and nothing else.</b> Neither changes for as long as the instance exists. So the
/// marks never change an object at a deploy, and a controller watching the cluster selects what Lembos installed with a
/// label selector. Everything else — the subject, the environment, the slot, what was applied — is for the Orchestrator
/// to answer by the id. A spec version or a build stamped on every object would restart every pod at every deploy.
/// </para>
/// <para>
/// <b>The Worker stamps them, and asks a module to only where no provider can.</b> A chart's objects get them as Helm
/// renders them (<c>HelmPostRenderer</c>). A module's resources get them through the AWS provider's
/// <c>default_tags</c>, the Google provider's <c>default_labels</c> and <c>azapi</c>'s <c>default_tags</c>.
/// <c>azurerm</c> has no provider-wide tags, so the Orchestrator hands the same two tags to its module as
/// <c>instance.marks</c>, and the module merges them into each resource's tags.
/// </para>
/// </remarks>
/// <param name="InstanceId">
/// The instance the work is for: a component's or a resource's placement, or a level's.
/// </param>
/// <param name="Type">
/// What the instance realises, as a mark writes it: <c>component</c>, <c>resource</c>, <c>foundation</c> or
/// <c>slot</c>.
/// </param>
public sealed record InstanceMark(Guid InstanceId, string Type)
{
    public const string InstanceLabel = "lembos.dev/instance";
    public const string TypeLabel = "lembos.dev/instance-type";
    public const string InstanceTag = "lembos:instance";
    public const string TypeTag = "lembos:instance-type";
    /// <summary>The marks named with letters and hyphens alone, for the clouds whose names take no <c>:</c>.</summary>
    public const string InstanceHyphenKey = "lembos-instance";
    public const string TypeHyphenKey = "lembos-instance-type";

    internal static InstanceMark Of(Guid instanceId, InstanceType type) => new(instanceId, type.ToString().ToLowerInvariant());

    /// <summary>The labels a chart's objects carry, in the order they are written.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Labels =>
        [new(InstanceLabel, InstanceId.ToString()), new(TypeLabel, Type)];

    /// <summary>The tags a module's AWS resources carry, in the order they are written.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Tags =>
        [new(InstanceTag, InstanceId.ToString()), new(TypeTag, Type)];

    /// <summary>
    /// The labels a module's Google resources carry, in the order they are written. Google's label keys allow no
    /// <c>:</c> and no <c>.</c>, and its values must be lower case, as the id and the type are.
    /// </summary>
    public IReadOnlyList<KeyValuePair<string, string>> GoogleLabels => HyphenMarks;

    /// <summary>
    /// The tags a module's Azure resources carry, in the order they are written. Traffic Manager and Front Door refuse
    /// a <c>:</c> in a tag's name, and one spelling for every resource type keeps the marks one thing to search for.
    /// </summary>
    public IReadOnlyList<KeyValuePair<string, string>> AzureTags => HyphenMarks;

    private IReadOnlyList<KeyValuePair<string, string>> HyphenMarks =>
        [new(InstanceHyphenKey, InstanceId.ToString()), new(TypeHyphenKey, Type)];
}
