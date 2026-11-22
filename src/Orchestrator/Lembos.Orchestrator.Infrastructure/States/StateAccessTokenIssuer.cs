using System.Security.Cryptography;
using System.Text.Json;
using Lembos.Orchestrator.Application.Delivery.States;
using Microsoft.AspNetCore.DataProtection;

namespace Lembos.Orchestrator.Infrastructure.States;

/// <summary>
/// Access to kept state as a time-limited Data Protection token, with the key ring the credential protectors use and a
/// purpose of its own (ADR012).
/// </summary>
/// <remarks>Stateless, so any replica answers for a token another issued, and nothing stored can leak.</remarks>
internal sealed class StateAccessTokenIssuer(IDataProtectionProvider provider) : IStateAccessTokenIssuer
{
    /// <summary>Changing it refuses every access issued before the change.</summary>
    internal const string Purpose = "Lembos.Orchestrator.StateAccess";

    private readonly ITimeLimitedDataProtector _protector = provider.CreateProtector(Purpose).ToTimeLimitedDataProtector();

    public string Issue(StateAccessGrant grant, DateTimeOffset expiresAt) =>
        _protector.Protect(JsonSerializer.Serialize(grant), expiresAt);

    public StateAccessGrant? Read(string token)
    {
        try
        {
            return JsonSerializer.Deserialize<StateAccessGrant>(_protector.Unprotect(token));
        }
        catch (Exception refused) when (refused is CryptographicException or FormatException or JsonException)
        {
            return null;
        }
    }
}
