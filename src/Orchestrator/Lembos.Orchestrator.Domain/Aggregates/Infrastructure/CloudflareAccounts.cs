using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure;

/// <summary>How a Cloudflare account id is written, defined once for the account's own token and its target.</summary>
internal static class CloudflareAccounts
{
    /// <summary>
    /// <paramref name="value"/> as Cloudflare writes an account id: 32 hexadecimal characters, in lower case.
    /// </summary>
    /// <exception cref="OrchestratorDomainException">When it is not one.</exception>
    public static string Id(string value)
    {
        var id = value.Trim().ToLowerInvariant();

        return id.Length == 32 && id.All(char.IsAsciiHexDigitLower)
            ? id
            : throw new OrchestratorDomainException(
                $"'{value.Trim()}' is not a Cloudflare account id. One is 32 hexadecimal characters, as the dashboard "
                + "shows it under Account home.");
    }
}
