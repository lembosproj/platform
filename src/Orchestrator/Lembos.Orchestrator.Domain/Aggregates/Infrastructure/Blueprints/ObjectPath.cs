using System.Diagnostics.CodeAnalysis;
using System.Text;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

/// <summary>
/// A field of an object a chart installs, as a plain JSONPath of members and list indexes:
/// <c>.status.loadBalancer.ingress[0].hostname</c>, <c>.metadata.annotations['kubernetes.io/ingress.class']</c>.
/// </summary>
/// <remarks>
/// A subset on purpose: no wildcards, filters or recursion (see ADR014). It is parsed here, once, so the Worker walks
/// the segments it is sent and never reads the text again.
/// </remarks>
public sealed record ObjectPath
{
    private ObjectPath(IReadOnlyList<ObjectPathSegment> segments) => Segments = segments;

    public IReadOnlyList<ObjectPathSegment> Segments { get; }

    public static ObjectPath Parse(string? written) =>
        TryParse(written, out var path, out var problem) ? path : throw new OrchestratorDomainException(problem);

    public static bool TryParse(string? written, [NotNullWhen(true)] out ObjectPath? path, [NotNullWhen(false)] out string? problem)
    {
        path = null;
        var text = written?.Trim() ?? string.Empty;

        if (text.StartsWith('$'))
            text = text[1..];

        if (text.Length > 0 && text[0] is not ('.' or '['))
            text = $".{text}";

        var segments = new List<ObjectPathSegment>();
        var at = 0;

        while (at < text.Length)
        {
            if (text[at] == '.')
            {
                var end = at + 1;
                while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] is '_' or '-'))
                    end++;

                if (end == at + 1)
                    return Refused($"'{written}' has an empty or unreadable name at position {at + 1}", out problem);

                segments.Add(ObjectPathSegment.OfMember(text[(at + 1)..end]));
                at = end;
            }
            else if (text[at] == '[')
            {
                var close = text.IndexOf(']', at);
                if (close < 0)
                    return Refused($"'{written}' opens a '[' it never closes", out problem);

                var inside = text[(at + 1)..close];

                if (inside.Length > 2 && inside[0] == '\'' && inside[^1] == '\'')
                    segments.Add(ObjectPathSegment.OfMember(inside[1..^1]));
                else if (int.TryParse(inside, out var index) && index >= 0)
                    segments.Add(ObjectPathSegment.OfIndex(index));
                else
                {
                    return Refused(
                        $"'{written}' reads '[{inside}]', and a path takes a list index — [0] — or a quoted name — ['a.b']. "
                        + "Wildcards and filters are not read",
                        out problem);
                }

                at = close + 1;
            }
            else
            {
                return Refused($"'{written}' has '{text[at]}' at position {at + 1}, where a '.' or a '[' belongs", out problem);
            }
        }

        if (segments.Count == 0)
            return Refused("A path names the field it reads — .status.loadBalancer.ingress[0].hostname", out problem);

        path = new ObjectPath(segments);
        problem = null;
        return true;
    }

    public bool Equals(ObjectPath? other) => other is not null && Segments.SequenceEqual(other.Segments);

    public override int GetHashCode() => Segments.Aggregate(0, HashCode.Combine);

    /// <summary>
    /// As a JSONPath. A name with any character other than letters, digits, '_' and '-' is quoted:
    /// <c>.metadata.annotations['a.b']</c>.
    /// </summary>
    public override string ToString()
    {
        var written = new StringBuilder();

        foreach (var segment in Segments)
        {
            if (segment.Index is { } index)
                written.Append('[').Append(index).Append(']');
            else if (segment.Member!.All(character => char.IsLetterOrDigit(character) || character is '_' or '-'))
                written.Append('.').Append(segment.Member);
            else
                written.Append("['").Append(segment.Member).Append("']");
        }

        return written.ToString();
    }

    private static bool Refused(string sentence, out string problem)
    {
        problem = sentence.EndsWith('.') ? sentence : $"{sentence}.";
        return false;
    }
}

/// <summary>One step of an <see cref="ObjectPath"/>: a member by name, or a list item by index.</summary>
public sealed record ObjectPathSegment(string? Member, int? Index)
{
    public static ObjectPathSegment OfMember(string member) => new(member, null);

    public static ObjectPathSegment OfIndex(int index) => new(null, index);
}
