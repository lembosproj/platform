using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;

/// <summary>Where an Environment sits in the delivery pipeline: dev, test, staging, prod.</summary>
/// <remarks>
/// A closed set, because governance policies and placement rules match on it. A guardrail scoped to production has to
/// match every production environment, so the aliases resolve each common spelling to one stage.
/// <para>
/// Distinct from <c>EnvironmentType</c> (Shared/Dedicated), which says how an environment is provisioned and shared.
/// A stage says how much it matters.
/// </para>
/// </remarks>
public sealed class EnvironmentStage : ValueObject
{
    public static readonly EnvironmentStage Development = new("dev", ["development"], order: 10);
    public static readonly EnvironmentStage Test = new("test", ["testing", "qa"], order: 20);
    public static readonly EnvironmentStage Staging = new("staging", ["stage", "preprod", "pre-production"], order: 30);
    public static readonly EnvironmentStage Production = new("prod", ["production", "live"], order: 40);

    private static readonly IReadOnlyList<EnvironmentStage> All = [Development, Test, Staging, Production];

    public string Value { get; private set; } = null!;

    /// <summary>
    /// Position in the pipeline, rising toward production. It answers whether a version was tested somewhere less
    /// important first, without relying on names.
    /// </summary>
    public int Order { get; private set; }

    private readonly List<string> _aliases = [];

    /// <summary>
    /// The other spellings that parse to this stage — <c>preprod</c> for staging, <c>live</c> for prod.
    /// </summary>
    public IReadOnlyList<string> Aliases => _aliases.AsReadOnly();

    // EF Core
    private EnvironmentStage() { }

    private EnvironmentStage(string value, IEnumerable<string> aliases, int order)
    {
        Value = value;
        Order = order;
        _aliases.AddRange(aliases);
    }

    public static IReadOnlyList<EnvironmentStage> GetAll() => All;

    public bool IsProduction => this == Production;

    public override string ToString() => Value;

    public static bool TryParse(string? value, out EnvironmentStage result)
    {
        result = null!;

        if (string.IsNullOrWhiteSpace(value))
            return false;

        var candidate = value.Trim();

        var match = All.FirstOrDefault(stage =>
            string.Equals(stage.Value, candidate, StringComparison.OrdinalIgnoreCase) ||
            stage._aliases.Contains(candidate, StringComparer.OrdinalIgnoreCase));

        if (match is null)
            return false;

        result = match;
        return true;
    }

    public static EnvironmentStage Parse(string value) =>
        TryParse(value, out var result)
            ? result
            : throw new OrchestratorDomainException(
                $"'{value}' is not a known stage. Known stages: {string.Join(", ", All.Select(s => s.Value))}.");

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Value;
    }
}
