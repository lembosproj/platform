namespace Lembos.Core.Authorization;

/// <summary>The principals both services seed under reserved identifiers, which no sync carries between them.</summary>
/// <remarks>
/// The Orchestrator starts no Identity sync for these, so a person among them never waits on one (ADR007). One
/// definition keeps the two services from disagreeing when a principal is added.
/// </remarks>
public static class SeededPrincipals
{
    public static bool Contains(Guid principalId) =>
        principalId == GlobalAdminUser.Id
        || principalId == PlatformPrincipal.Id
        || BuiltInServiceAccounts.All.Any(account => account.Id == principalId);
}
