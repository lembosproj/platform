namespace Lembos.Portal.Components.Shared;

/// <summary>
/// The closed set of lifecycle stages, spelled the way the domain spells them.
/// </summary>
/// <remarks>
/// Hard-coded rather than fetched because <c>LifecycleStage</c> is closed by design. Governance policies match on it,
/// so a free-form value would leave a guardrail that looks configured but enforces nothing. The stages are named once
/// here rather than at each dropdown and each filter. A spelling that differs from the domain's would give a filter
/// that matches no rows and a form that is always refused.
/// </remarks>
public static class LifecycleStages
{
    public const string Experimental = "experimental";
    public const string Beta = "beta";
    public const string Production = "production";
    public const string Deprecated = "deprecated";
    public const string Retired = "retired";

    /// <summary>In order of maturity, which is the order a reader expects to choose from.</summary>
    public static IReadOnlyList<string> All { get; } =
        [Experimental, Beta, Production, Deprecated, Retired];
}
