namespace Lembos.Orchestrator.GraphQL.Execution;

/// <summary>What one query may cost, and what one is charged against its caller's window at the least.</summary>
public static class OperationCost
{
    /// <summary>The field and type cost one request may reach before it is refused unexecuted (see ADR009).</summary>
    /// <remarks>A constant, not inline in the cost options, because a caller's window is sized against it.</remarks>
    public const int Maximum = 5_000;

    /// <summary>The least a query is charged, however little its fields are priced at.</summary>
    /// <remarks>
    /// A list whose rows resolve nothing further prices at almost nothing, and still costs a round trip (ADR009).
    /// A hundred is the price of ten resolvers, so a loop of cheap lists gets at most three thousand a minute.
    /// </remarks>
    public const int MinimumCharge = 100;
}
