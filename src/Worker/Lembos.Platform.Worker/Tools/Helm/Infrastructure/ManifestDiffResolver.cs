using System.Text;

namespace Lembos.Platform.Worker.Tools.Helm.Infrastructure;

/// <summary>What is different between what a release holds and what this rollout would install.</summary>
/// <param name="HasChanges">
/// Whether anything differs. False is a success rather than a no-op — the rollout still runs, because a
/// release whose manifest matches but whose pods do not is put right by upgrading.
/// </param>
/// <param name="Transcript">The difference, as a person reads it.</param>
public sealed record ManifestDifference(bool HasChanges, string Transcript);

/// <summary>
/// Compares two Kubernetes manifests, line by line.
/// </summary>
/// <remarks>
/// <b>Terraform's plan in the only sense that matters to a reader, and produced rather than predicted.</b>
/// The left side is what <c>helm get manifest</c> reports and the right is what <c>helm template</c> just
/// rendered, so what this shows is a difference between two documents rather than a tool's opinion of
/// one. A first install has no left side, which reads as every resource being added — which is true.
/// <para>
/// <b>A line comparison rather than a structural one, deliberately.</b> Parsing both sides into Kubernetes
/// objects and diffing field by field would read better and is what <c>helm diff</c> does with a plugin —
/// and it needs a YAML parser, a scheme that knows which fields the API server defaults, and an opinion
/// about every resource type. Without those, a structural diff reports differences the cluster would
/// never have applied, which is worse than an honest textual one: a reader who sees noise stops reading
/// the diff, and the diff is the thing they are being asked to approve.
/// </para>
/// <para>
/// The consequence is that a reordering reads as a change. Helm renders templates in a stable order, so
/// that is rare in practice, and it errs towards showing too much rather than too little — which is the
/// right direction for something a person agrees to before it touches production.
/// </para>
/// </remarks>
internal static class ManifestDiffResolver
{
    /// <summary>How many lines of difference are worth printing before saying how many more there are.</summary>
    /// <remarks>
    /// A chart that adds a CRD renders thousands of lines, and a reader asked to approve that scrolls
    /// past it rather than reading it. The count that follows is what they actually act on.
    /// </remarks>
    private const int MaxLines = 400;

    public static ManifestDifference Between(string before, string after)
    {
        var left = Lines(before);
        var right = Lines(after);

        if (left.SequenceEqual(right, StringComparer.Ordinal))
        {
            return new ManifestDifference(
                HasChanges: false,
                left.Count == 0
                    ? "Nothing is installed, and this chart renders nothing."
                    : "No changes. What is installed already matches what this rollout would install.");
        }

        var removed = new HashSet<string>(left, StringComparer.Ordinal);
        removed.ExceptWith(right);

        var added = new HashSet<string>(right, StringComparer.Ordinal);
        added.ExceptWith(left);

        var transcript = new StringBuilder();

        transcript.AppendLine(
            left.Count == 0
                ? $"First install: {right.Count} line(s) of manifest, all new."
                : $"{added.Count} line(s) added, {removed.Count} removed.");

        transcript.AppendLine();

        var shown = 0;

        foreach (var line in right)
        {
            if (!added.Contains(line))
                continue;

            if (++shown > MaxLines)
                break;

            transcript.Append("+ ").AppendLine(line);
        }

        foreach (var line in left)
        {
            if (!removed.Contains(line))
                continue;

            if (++shown > MaxLines)
                break;

            transcript.Append("- ").AppendLine(line);
        }

        if (shown > MaxLines)
            transcript.AppendLine($"… and {shown - MaxLines} more.");

        return new ManifestDifference(HasChanges: true, transcript.ToString());
    }

    /// <summary>
    /// A manifest's lines, without the noise two renders of the same chart differ by.
    /// </summary>
    /// <remarks>
    /// Blank lines and YAML document separators are dropped, and trailing whitespace is trimmed. Helm emits
    /// them differently between <c>template</c> and <c>get manifest</c>: the latter carries a
    /// <c>---\n# Source:</c> preamble that the former does not always carry. A diff that reported those would
    /// report a change on every rollout that changed nothing.
    /// </remarks>
    internal static List<string> Lines(string manifest) =>
    [
        .. manifest
            .Split('\n')
            .Select(line => line.TrimEnd())
            .Where(line => line.Length > 0 && line != "---")
    ];
}
