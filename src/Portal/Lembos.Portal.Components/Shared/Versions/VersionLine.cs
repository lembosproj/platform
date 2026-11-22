using Lembos.Orchestrator.GraphQL.Client;

namespace Lembos.Portal.Components.Shared.Versions;

/// <summary>
/// The line a list of versions shows for each version. It says when and by whom the version was published (for a
/// draft, when and by whom it was started), then where it is in use, and why it was deprecated or withdrawn. These are
/// the server's facts, put into words.
/// </summary>
/// <remarks>
/// It does not show what a version is made of, because that reads the same on every row ("blueprint 2.6.0 ·
/// 2 environments · 2-stop release path") and so does not tell two versions apart.
/// </remarks>
public static class VersionLine
{
    /// <param name="use">
    /// Where it is in use, in a few words (<see cref="Running"/>, <see cref="Built"/>, <see cref="UsedBy"/>).
    /// </param>
    public static string? Of(IVersionAuditFields? audit, VersionStatus status, string? use)
    {
        if (audit is null)
            return use;

        var made = audit.PublishedAt is { } published && status != VersionStatus.Draft
            ? $"Published {RelativeTime.Ago(published)}{By(audit.PublishedBy)}"
            : $"Started {RelativeTime.Ago(audit.CreatedAt)}{By(audit.CreatedBy)}";
        var why = audit.Reason is { Length: > 0 } reason
            ? $"{StatusPresentation.Label(status).ToLowerInvariant()}: {reason}"
            : null;

        return string.Join(" · ", new[] { made, use, why }.Where(part => part is { Length: > 0 }));
    }

    /// <summary>A spec version's use: the slots running it now.</summary>
    public static string? Running(int placements) => placements switch
    {
        0 => null,
        1 => "running in 1 slot",
        _ => $"running in {placements} slots"
    };

    /// <summary>An environment version's use: its foundation and the slots that are built from it now.</summary>
    public static string? Built(bool foundation, int slots) => (foundation, slots) switch
    {
        (false, 0) => null,
        (true, 0) => "built in the foundation",
        (false, _) => slots == 1 ? "built in 1 slot" : $"built in {slots} slots",
        _ => slots == 1 ? "built in the foundation and 1 slot" : $"built in the foundation and {slots} slots"
    };

    /// <summary>A blueprint version's use: the subjects of its kind whose version in force is made from it.</summary>
    /// <param name="kind">What its blueprint builds, singular: "component", "resource", "environment".</param>
    public static string? UsedBy(int subjects, string kind) => subjects switch
    {
        0 => null,
        1 => $"used by 1 {kind}",
        _ => $"used by {subjects} {kind}s"
    };

    private static string By(IActorFields? actor) => actor?.Name is { Length: > 0 } name ? $" by {name}" : "";
}
