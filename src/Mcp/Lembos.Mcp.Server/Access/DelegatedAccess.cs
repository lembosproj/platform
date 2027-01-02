namespace Lembos.Mcp.Server.Access;

/// <summary>What one request may do: read as the person, through the AI Agent Runner (ADR006).</summary>
/// <param name="Token">The delegated token. It is sent to the Orchestrator and nowhere else.</param>
/// <param name="Permissions">
/// What the token may read. It decides which tools are offered; the Orchestrator still decides every call.
/// </param>
internal sealed record DelegatedAccess(string Token, IReadOnlySet<string> Permissions);
