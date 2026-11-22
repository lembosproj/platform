using System.Globalization;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

/// <summary>One step of a value's name: a member of an object, or an item of a list.</summary>
public readonly record struct ValuePathSegment(string? Member, int? Index)
{
    public bool IsIndex => Index is not null;

    public override string ToString() => Index is { } index ? $"[{index}]" : Member!;
}

/// <summary>
/// A value's name, read as a path into the input it fills. <c>ingress.host</c> is a member of <c>ingress</c>, and
/// <c>ports[0].port</c> is a member of the first item of <c>ports</c>. So one part of a list item can be answered on
/// its own, as one member of an object can.
/// </summary>
public static class ValuePath
{
    /// <summary>The input a value fills — its name up to the first member or item.</summary>
    public static string Root(string name)
    {
        var end = name.IndexOfAny(['.', '[']);
        return end < 0 ? name : name[..end];
    }

    /// <summary>
    /// Where in its input a value sits: <c>host</c> for <c>ingress.host</c>, <c>[0].port</c> for <c>ports[0].port</c>.
    /// Empty for the whole input.
    /// </summary>
    public static string MemberPath(string name)
    {
        var rest = name[Root(name).Length..];
        return rest.StartsWith('.') ? rest[1..] : rest;
    }

    public static bool IsWithin(string name, string input) =>
        string.Equals(Root(name), input, StringComparison.Ordinal);

    /// <summary>
    /// Whether <paramref name="name"/> is <paramref name="path"/> or a part of it: a member
    /// (<c>ingress.annotations.team</c> under <c>ingress.annotations</c>) or an item (<c>ingress.hosts[0]</c>).
    /// </summary>
    public static bool IsUnder(string name, string path) =>
        name == path
        || name.StartsWith(path + ".", StringComparison.Ordinal)
        || name.StartsWith(path + "[", StringComparison.Ordinal);

    /// <summary>The steps of a name, members and items in order; empty for a name that says nothing.</summary>
    public static IReadOnlyList<ValuePathSegment> Parse(string name)
    {
        var segments = new List<ValuePathSegment>();

        foreach (var part in name.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            var open = part.IndexOf('[');
            var member = open < 0 ? part : part[..open];

            if (member.Length > 0)
                segments.Add(new ValuePathSegment(member, null));

            while (open >= 0)
            {
                var close = part.IndexOf(']', open);
                if (close < 0)
                    break;

                if (int.TryParse(part.AsSpan(open + 1, close - open - 1), NumberStyles.None, CultureInfo.InvariantCulture, out var index))
                    segments.Add(new ValuePathSegment(null, index));

                open = part.IndexOf('[', close);
            }
        }

        return segments;
    }

    /// <summary>A path written back as a name — the inverse of <see cref="Parse"/>.</summary>
    public static string Join(IEnumerable<ValuePathSegment> segments)
    {
        var text = new System.Text.StringBuilder();

        foreach (var segment in segments)
        {
            if (segment.IsIndex)
                text.Append(segment);
            else
                text.Append(text.Length == 0 ? "" : ".").Append(segment.Member);
        }

        return text.ToString();
    }

    /// <summary>
    /// The item a name sits in, when it is part of an item of <paramref name="input"/> — <c>(0, "port")</c> for
    /// <c>ports[0].port</c> — else null.
    /// </summary>
    public static (int Index, string Path)? ItemOf(string name, string input)
    {
        if (!name.StartsWith(input + "[", StringComparison.Ordinal))
            return null;

        var depth = Parse(input).Count;

        if (Parse(name) is not { } segments || segments.Count <= depth || segments[depth].Index is not { } index)
            return null;

        return (index, Join(segments.Skip(depth + 1)));
    }
}
