using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Catalog;

/// <summary>
/// How production-ready a Component or Api is. The constructor is private, so only the instances declared here exist.
/// </summary>
public sealed class LifecycleStage : ValueObject
{
    /// <summary>Not yet intended for real traffic; may change or vanish without notice.</summary>
    public static readonly LifecycleStage Experimental = new("experimental");

    /// <summary>Usable and supported, but not yet carrying production traffic.</summary>
    public static readonly LifecycleStage Beta = new("beta");

    /// <summary>Carrying production traffic and supported.</summary>
    public static readonly LifecycleStage Production = new("production");

    /// <summary>Still running, but consumers should migrate off it.</summary>
    public static readonly LifecycleStage Deprecated = new("deprecated");

    /// <summary>No longer running.</summary>
    public static readonly LifecycleStage Retired = new("retired");

    private static readonly IReadOnlyList<LifecycleStage> All =
    [
        Experimental, Beta, Production, Deprecated, Retired
    ];

    public string Value { get; private set; } = null!;

    // EF Core
    private LifecycleStage() { }

    private LifecycleStage(string value) => Value = value;

    public static IReadOnlyList<LifecycleStage> GetAll() => All;

    public override string ToString() => Value;

    public static bool TryParse(string? value, out LifecycleStage result)
    {
        result = null!;

        if (string.IsNullOrWhiteSpace(value))
            return false;

        var match = All.FirstOrDefault(stage =>
            string.Equals(stage.Value, value.Trim(), StringComparison.OrdinalIgnoreCase));

        if (match is null)
            return false;

        result = match;
        return true;
    }

    public static LifecycleStage Parse(string value) =>
        TryParse(value, out var result)
            ? result
            : throw new OrchestratorDomainException(
                $"'{value}' is not a known lifecycle stage. Known stages: {string.Join(", ", All.Select(s => s.Value))}.");

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Value;
    }
}
