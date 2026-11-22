using Microsoft.Extensions.Logging;

namespace Lembos.Identity.Client;

/// <summary>
/// The token that one service account acts with. It is fetched when first asked for, shared, and renewed before it
/// expires.
/// </summary>
/// <remarks>
/// One instance per account, for the life of the process; see <c>AddServiceAccountToken</c>. A cache that lived
/// only as long as a handler chain would create tokens far more often than needed, on a schedule that nothing
/// states, and the token endpoint limits requests per client id.
/// <para>
/// The token is renewed once four fifths of its lifetime have passed. The time is measured on this process's
/// monotonic clock, from when the token was asked for. <c>expires_in</c> is a duration, so a local clock that
/// disagrees with the issuer's clock changes nothing. Reading the token's own <c>exp</c> would make renewal
/// depend on the two clocks agreeing. A token that Identity gave no lifetime for is kept until it is refused. The
/// 401 that a resource server returns remains the fallback, for a token that ended early: see
/// <see cref="RenewAsync"/>.
/// </para>
/// <para>
/// A service is given a source only where it acts as itself. The Worker acts as the platform, limited by the roles
/// of the account each module runs as. The Portal forwards the signed-in person's token on every read and write.
/// It holds exactly one account: the watcher that follows what changes (ADR013), which reads nothing itself.
/// </para>
/// </remarks>
/// <param name="tokens">A token client per request, made from the factory: see <see cref="TokenClient"/>.</param>
public sealed class ServiceAccountTokenSource(
    ClientCredential credential,
    IReadOnlyList<string> scopes,
    Func<TokenClient> tokens,
    ILogger<ServiceAccountTokenSource> logger,
    TimeProvider? clock = null)
{
    // Leaves a minute of a five-minute token, so a call never sets out with one that lapses on the way.
    private const double RenewAtFractionOfLifetime = 0.8;

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile Held? _held;

    public string ClientId => credential.ClientId;

    /// <summary>The held token, or a new one when none is held or it is due for renewal.</summary>
    /// <exception cref="TokenRefusedException">Identity refused to issue one.</exception>
    public async Task<string> GetTokenAsync(CancellationToken cancellationToken)
    {
        if (Usable(_held) is { } held)
            return held;

        await _gate.WaitAsync(cancellationToken);
        try
        {
            // Re-checked inside the gate: several activities arrive together on a cold start, and without this
            // every one of them would mint its own token.
            return Usable(_held) ?? await AcquireAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// A token to retry with after a resource server refused <paramref name="refused"/>. It is a new token, unless
    /// another caller has renewed it already.
    /// </summary>
    /// <remarks>
    /// The caller passes the refused token rather than asking for a renewal. Calls that start together with one
    /// token are refused together. If each of them renewed, they would spend the client's request limit on new
    /// tokens, and only the last one would be kept.
    /// </remarks>
    /// <exception cref="TokenRefusedException">Identity refused to issue one.</exception>
    public async Task<string> RenewAsync(string refused, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return Usable(_held) is { } held && held != refused
                ? held
                : await AcquireAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    private string? Usable(Held? held) =>
        held is not null && (held.RenewAfter is not { } renewAfter || _clock.GetElapsedTime(held.AskedAt) < renewAfter)
            ? held.Token
            : null;

    private async Task<string> AcquireAsync(CancellationToken cancellationToken)
    {
        // Timed from before the request, so the token's lifetime is taken as starting no later than it did.
        var askedAt = _clock.GetTimestamp();

        var response = await tokens().RequestAsync(credential, TokenGrant.ClientCredentials(scopes), cancellationToken);

        if (!response.Issued)
        {
            // The body carries the OAuth error, which is the only thing that distinguishes "key not registered"
            // from "this client has no service account" from "the account requires delegation".
            logger.LogError("Could not obtain a token for {ClientId}: {Status} {Body}",
                credential.ClientId, response.Status, response.Body);

            throw new TokenRefusedException(credential.ClientId, response);
        }

        _held = new Held(response.AccessToken!, askedAt, response.ExpiresIn * RenewAtFractionOfLifetime);

        logger.LogInformation("Acquired an access token for {ClientId}.", credential.ClientId);
        return response.AccessToken!;
    }

    private sealed record Held(string Token, long AskedAt, TimeSpan? RenewAfter);
}

/// <summary>Identity refused to issue a client's token; <see cref="Response"/> says why.</summary>
public sealed class TokenRefusedException(string clientId, TokenResponse response)
    : InvalidOperationException(
        $"The Identity Server refused a token for '{clientId}' ({(int)response.Status}): {response.Describe()}")
{
    public string ClientId { get; } = clientId;

    public TokenResponse Response { get; } = response;
}
