using System.Globalization;
using System.Text;

namespace Lembos.Core.Delivery;

/// <summary>One step of a value's name: a member of an object or a key of a map, or an item of a list.</summary>
public readonly record struct ValueNameSegment(string? Member, int? Index)
{
    public bool IsIndex => Index is not null;
}

/// <summary>
/// How a value's name is written and read: <c>ingress.host</c>, <c>ports[0].port</c>, and a member or a map key that
/// holds a dot, a bracket or a quote in quotes, <c>nodeSelector["kubernetes.io/os"]</c>.
/// </summary>
/// <remarks>
/// One definition, for the Orchestrator that stores and resolves the names and the Portal that writes and reads them.
/// A map's entries are values of their own, named by their keys, and Kubernetes keys are full of dots: read at its
/// dots, <c>nodeSelector.lembos.dev/role</c> was placed as <c>nodeSelector: {lembos: {"dev/role": ...}}</c>, which
/// Kubernetes refuses (found in the AKS install test of 1.0.0-rc.1). A plain member is still written with a dot, so
/// every name stored before reads as it did.
/// </remarks>
public static class ValueName
{
    /// <summary>The steps of a name, members and items in order; empty for a name that says nothing.</summary>
    /// <remarks>
    /// Read leniently, as names were before quoting: an empty member is skipped, and an index that is not a number is
    /// dropped. A name may also start at a bracket, as the part of a name below its input does (<c>[0].port</c>).
    /// </remarks>
    public static IReadOnlyList<ValueNameSegment> Parse(string name)
    {
        var segments = new List<ValueNameSegment>();
        var at = 0;

        while (at < name.Length)
        {
            if (name[at] == '.')
            {
                at++;
                continue;
            }

            if (name[at] != '[')
            {
                var end = name.IndexOfAny(['.', '['], at);
                end = end < 0 ? name.Length : end;
                segments.Add(new ValueNameSegment(name[at..end], null));
                at = end;
                continue;
            }

            if (at + 1 < name.Length && name[at + 1] == '"')
            {
                var (key, next) = Quoted(name, at + 2);
                segments.Add(new ValueNameSegment(key, null));
                at = next < name.Length && name[next] == ']' ? next + 1 : next;
                continue;
            }

            var close = name.IndexOf(']', at);
            if (close < 0)
                break;

            if (int.TryParse(name.AsSpan(at + 1, close - at - 1), NumberStyles.None, CultureInfo.InvariantCulture, out var index))
                segments.Add(new ValueNameSegment(null, index));

            at = close + 1;
        }

        return segments;
    }

    /// <summary>A path written back as a name: the inverse of <see cref="Parse"/>.</summary>
    public static string Join(IEnumerable<ValueNameSegment> segments)
    {
        var text = new StringBuilder();

        foreach (var segment in segments)
        {
            if (segment.Index is { } index)
                text.Append('[').Append(index.ToString(CultureInfo.InvariantCulture)).Append(']');
            else
                AppendMember(text, segment.Member!);
        }

        return text.ToString();
    }

    /// <summary>The name of <paramref name="member"/> inside <paramref name="name"/>, a map's key quoted where it must be.</summary>
    public static string Member(string name, string member)
    {
        var text = new StringBuilder(name);
        AppendMember(text, member);
        return text.ToString();
    }

    /// <summary>Whether <paramref name="member"/> is written with a dot, rather than quoted in brackets.</summary>
    public static bool IsPlain(string member) =>
        member.Length > 0 && member.IndexOfAny(['.', '[', ']', '"', '\\']) < 0;

    private static void AppendMember(StringBuilder text, string member)
    {
        if (IsPlain(member))
        {
            if (text.Length > 0)
                text.Append('.');

            text.Append(member);
            return;
        }

        text.Append("[\"");

        foreach (var character in member)
        {
            if (character is '"' or '\\')
                text.Append('\\');

            text.Append(character);
        }

        text.Append("\"]");
    }

    /// <summary>A quoted key read from <paramref name="start"/>, and where reading stopped: after its closing quote.</summary>
    private static (string Key, int Next) Quoted(string name, int start)
    {
        var key = new StringBuilder();
        var at = start;

        while (at < name.Length && name[at] != '"')
        {
            if (name[at] == '\\' && at + 1 < name.Length)
                at++;

            key.Append(name[at]);
            at++;
        }

        return (key.ToString(), Math.Min(at + 1, name.Length));
    }
}
