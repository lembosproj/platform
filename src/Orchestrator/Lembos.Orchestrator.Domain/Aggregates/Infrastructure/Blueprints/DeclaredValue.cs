namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

/// <summary>
/// What a value comes to before any side supplies it, as the resolver reads it: one <see cref="ValueExpression"/>, or
/// an object assembled member by member.
/// </summary>
public abstract record DeclaredValue
{
    private protected DeclaredValue() { }

    public sealed record Leaf(ValueExpression Expression) : DeclaredValue
    {
        public override string ToString() => Expression.ToString();
    }

    /// <summary>
    /// An object assembled member by member, each member a value of its own. This is how <c>image</c> takes its
    /// repository and digest from two different reads without an expression that builds objects.
    /// </summary>
    public sealed record Composite(IReadOnlyDictionary<string, DeclaredValue> Members) : DeclaredValue
    {
        public override string ToString() =>
            $"{{ {string.Join(", ", Members.Select(member => $"{member.Key}: {member.Value}"))} }}";
    }
}

public static class DeclaredValueExtensions
{
    /// <summary>Every reference the value reads at any depth, including those a template interpolates.</summary>
    public static IEnumerable<ValueReference> References(this DeclaredValue value) => value switch
    {
        DeclaredValue.Leaf leaf => leaf.Expression.Reads,
        DeclaredValue.Composite composite => composite.Members.Values.SelectMany(References),
        _ => []
    };

    /// <summary>
    /// Every reference the value reads, with the member path it sits at: the empty string for a leaf, <c>host</c> for a
    /// composite member, and a dotted path for one nested deeper.
    /// </summary>
    /// <remarks>
    /// The path lets a rule about values read from the environment name the member it means. Without it, where one
    /// member's value comes from would decide the rule for every member beside it.
    /// </remarks>
    public static IEnumerable<(string Path, ValueReference Reference)> ReferencesByPath(
        this DeclaredValue value,
        string path = "")
    {
        if (value is DeclaredValue.Composite composite)
        {
            foreach (var member in composite.Members)
            {
                var memberPath = path.Length == 0 ? member.Key : $"{path}.{member.Key}";
                foreach (var found in member.Value.ReferencesByPath(memberPath))
                    yield return found;
            }

            yield break;
        }

        foreach (var reference in value.References())
            yield return (path, reference);
    }

    /// <summary>
    /// The value at a member path within this one, or null where the path names nothing this value declares. An empty
    /// path is the value itself.
    /// </summary>
    public static DeclaredValue? At(this DeclaredValue value, string path)
    {
        if (path.Length == 0)
            return value;

        var (head, rest) = path.Split('.', 2) is [var first, var remainder]
            ? (first, remainder)
            : (path, string.Empty);

        return value is DeclaredValue.Composite composite
               && composite.Members.TryGetValue(head, out var member)
            ? member.At(rest)
            : null;
    }
}
