namespace Lembos.Core.Http;

/// <summary>The Portal's query console, which runs a query a person typed, as that person.</summary>
public static class ApiConsole
{
    /// <summary>
    /// Marks a request the console sends. The Orchestrator charges it to the person's rate limits, where the Portal's
    /// own requests are not charged (ADR009). Only the Portal holds tokens issued to its client, so nobody else can
    /// send one of its requests without this mark.
    /// </summary>
    public const string Header = "Lembos-Api-Console";
}
