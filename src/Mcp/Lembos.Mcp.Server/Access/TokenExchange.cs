using System.Collections.Frozen;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Lembos.Core.Authorization;
using Lembos.Identity.Client;
using Microsoft.Extensions.Caching.Memory;

namespace Lembos.Mcp.Server.Access;

/// <summary>Exchanges a person's token for one the AI Agent Runner reads with, once per token (ADR006).</summary>
/// <remarks>
/// The answer is kept in this process until the person's token ends, a few minutes at most. A refusal is kept as
/// long: the same token is refused again, and failed exchanges spend a budget all people share (ADR006). Entries are
/// keyed by a hash, so the person's token is not kept.
/// </remarks>
internal sealed class TokenExchange(
    ClientCredential agentRunner,
    Func<TokenClient> identity,
    ILogger<TokenExchange> logger,
    TimeProvider clock) : IDisposable
{
    private readonly Lock _starting = new();
    private readonly MemoryCache _answers = new(new MemoryCacheOptions { SizeLimit = 10_000 });

    /// <returns>Null when Identity refuses, which only the person signing in again can change.</returns>
    /// <exception cref="IdentityUnavailableException">Identity gave no answer to keep.</exception>
    public async Task<DelegatedAccess?> ForAsync(
        string personsToken, DateTimeOffset expires, CancellationToken cancellationToken)
    {
        var key = KeyOf(personsToken);
        Task<DelegatedAccess?> exchange;

        // The task rather than its result, and under a lock, so calls that arrive together make one exchange.
        lock (_starting)
        {
            exchange = _answers.GetOrCreate(key, entry =>
            {
                entry.Size = 1;
                entry.AbsoluteExpirationRelativeToNow = Remaining(expires);
                return ExchangeAsync(personsToken);
            })!;
        }

        try
        {
            // Not cancelled with this request: others may wait for the same exchange.
            return await exchange.WaitAsync(cancellationToken);
        }
        catch when (exchange.IsFaulted)
        {
            _answers.Remove(key);
            throw;
        }
    }

    /// <summary>Forgets an answer the API no longer accepts, so the next request asks Identity again.</summary>
    public void Forget(string personsToken) => _answers.Remove(KeyOf(personsToken));

    public void Dispose() => _answers.Dispose();

    private static string KeyOf(string personsToken) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(personsToken)));

    private TimeSpan Remaining(DateTimeOffset expires)
    {
        var remaining = expires - clock.GetUtcNow();
        return remaining > TimeSpan.Zero ? remaining : TimeSpan.FromSeconds(1);
    }

    private async Task<DelegatedAccess?> ExchangeAsync(string personsToken)
    {
        TokenResponse answer;

        try
        {
            answer = await identity().RequestAsync(
                agentRunner,
                TokenGrant.Exchange(personsToken, TokenGrant.PlatformScope),
                CancellationToken.None);
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
        {
            throw new IdentityUnavailableException("The Identity Server did not answer.", error);
        }

        if (answer.Issued)
            return new DelegatedAccess(answer.AccessToken!, PermissionsIn(answer.AccessToken!));

        if (answer.Error is "invalid_grant")
        {
            logger.LogInformation("Identity refused to let the AI Agent Runner act: {Reason}", answer.Describe());
            return null;
        }

        logger.LogError("Could not exchange a person's token: {Status} {Reason}", answer.Status, answer.Describe());
        throw new IdentityUnavailableException($"The Identity Server answered {(int)answer.Status}.");
    }

    /// <summary>
    /// The permissions a token carries. Read without checking its signature, because it came from Identity itself.
    /// </summary>
    internal static IReadOnlySet<string> PermissionsIn(string token)
    {
        if (token.Split('.') is not [_, var payload, _])
            return FrozenSet<string>.Empty;

        using var claims = JsonDocument.Parse(Base64Url(payload));

        if (!claims.RootElement.TryGetProperty(LembosClaims.Permission, out var permissions))
            return FrozenSet<string>.Empty;

        // One value is written as a string, several as an array.
        return permissions.ValueKind is JsonValueKind.Array
            ? permissions.EnumerateArray().Select(each => each.GetString()!).ToFrozenSet(StringComparer.Ordinal)
            : new[] { permissions.GetString()! }.ToFrozenSet(StringComparer.Ordinal);
    }

    private static byte[] Base64Url(string text) => System.Buffers.Text.Base64Url.DecodeFromChars(text);
}

internal sealed class IdentityUnavailableException(string message, Exception? inner = null) : Exception(message, inner);
