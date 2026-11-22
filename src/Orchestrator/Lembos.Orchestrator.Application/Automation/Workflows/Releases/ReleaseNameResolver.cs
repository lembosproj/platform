using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Automation.Workflows.Releases;

/// <summary>
/// Works out the name of a release: its subject, the version it ships and its revision, as in
/// <c>checkout/orders-db-1-4-0-r1</c>. The name is in the subject's namespace and is unique among releases.
/// </summary>
/// <remarks>
/// A resource's release and a component's release have the same name shape. An environment's list shows both, so it
/// reads them the same way. A resource ships its spec version. A component ships a build, named by its tag, or by the
/// start of its digest where it has no tag. The revision counts the releases of that version: r1, then r2 when the same
/// version ships again.
/// </remarks>
internal static class ReleaseNameResolver
{
    /// <summary>The longest a name may be, as a qualified name allows.</summary>
    private const int MaxLength = 63;

    /// <summary>
    /// The name of the release of <paramref name="version"/> of <paramref name="subject"/>, at the first revision that
    /// no release has taken.
    /// </summary>
    internal static async ValueTask<QualifiedName> NameForAsync(
        IWorkflowReader workflows, QualifiedName subject, string version, CancellationToken ct)
    {
        for (var revision = 1; ; revision++)
        {
            var candidate = NameOf(subject, version, revision);

            if (await workflows.FindReleaseAsync(candidate.ToString(), ct) is null)
                return candidate;
        }
    }

    /// <summary>
    /// The name of <paramref name="revision"/> of <paramref name="version"/>. The version is written with only the
    /// characters a name allows. Where the whole name would be too long, the subject's name is cut short, never the
    /// version or the revision.
    /// </summary>
    internal static QualifiedName NameOf(QualifiedName subject, string version, int revision = 1)
    {
        var spelled = new string([.. version.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-')]).Trim('-');
        var tail = $"-{spelled}-r{revision}";
        var room = Math.Max(1, MaxLength - tail.Length);
        var name = subject.Name.Length <= room ? subject.Name : subject.Name[..room].TrimEnd('-');

        return QualifiedName.In(subject.Namespace, $"{name}{tail}".TrimStart('-'));
    }

    /// <summary>
    /// The name of a build in a release's name: its tag, or the start of its digest where it has no tag.
    /// </summary>
    internal static string VersionOf(string? tag, string digest)
    {
        if (tag is { Length: > 0 })
            return tag;

        var hex = digest.Split(':') is [_, var value] ? value : digest;
        return hex[..Math.Min(12, hex.Length)];
    }
}
