using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.SeedWork;

/// <summary>
/// The human-facing identity of a named aggregate: a namespace and a name, rendered <c>namespace/name</c> and unique
/// per type. Both parts follow DNS-label rules (ADR004).
/// </summary>
public sealed class QualifiedName : ValueObject
{
    /// <summary>Namespace used when a caller supplies only a name.</summary>
    public const string DefaultNamespace = "default";

    private const int MaxSegmentLength = 63;

    public string Namespace { get; private set; } = null!;
    public string Name { get; private set; } = null!;

    // EF Core
    private QualifiedName() { }

    public QualifiedName(string @namespace, string name)
    {
        Namespace = Validate(@namespace, nameof(@namespace));
        Name = Validate(name, nameof(name));
    }

    public static QualifiedName In(string @namespace, string name) => new(@namespace, name);

    public static QualifiedName Default(string name) => new(DefaultNamespace, name);

    public override string ToString() => $"{Namespace}/{Name}";

    /// <summary>Parses <c>namespace/name</c>, or a bare <c>name</c> into <see cref="DefaultNamespace"/>.</summary>
    public static bool TryParse(string? value, out QualifiedName result)
    {
        result = null!;

        if (string.IsNullOrWhiteSpace(value))
            return false;

        var parts = value.Split('/');

        var (@namespace, name) = parts.Length switch
        {
            1 => (DefaultNamespace, parts[0]),
            2 => (parts[0], parts[1]),
            _ => (string.Empty, string.Empty)
        };

        if (!IsValid(@namespace) || !IsValid(name))
            return false;

        result = new QualifiedName(@namespace, name);
        return true;
    }

    public static QualifiedName Parse(string value) =>
        TryParse(value, out var result)
            ? result
            : throw new OrchestratorDomainException($"'{value}' is not a valid qualified name.");

    /// <summary>Renames within the same namespace, as a new instance that the owning aggregate swaps in.</summary>
    public QualifiedName WithName(string name) => new(Namespace, name);

    public QualifiedName WithNamespace(string @namespace) => new(@namespace, Name);

    private static string Validate(string value, string part)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new OrchestratorDomainException($"Qualified name {part} is required.");
        if (!IsValid(value))
            throw new OrchestratorDomainException(
                $"Qualified name {part} '{value}' must be 1-{MaxSegmentLength} characters of " +
                "lowercase letters, digits, or hyphens, and may not start or end with a hyphen.");

        return value;
    }

    private static bool IsValid(string value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > MaxSegmentLength)
            return false;
        if (value[0] == '-' || value[^1] == '-')
            return false;

        foreach (var character in value)
        {
            var isAllowed = character is >= 'a' and <= 'z'
                or >= '0' and <= '9'
                or '-';

            if (!isAllowed)
                return false;
        }

        return true;
    }

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Namespace;
        yield return Name;
    }
}
