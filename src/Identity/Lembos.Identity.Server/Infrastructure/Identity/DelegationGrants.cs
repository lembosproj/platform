using Lembos.Identity.Server.Configuration;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;

namespace Lembos.Identity.Server.Infrastructure.Identity;

/// <summary>Who a person has authorised to act for them.</summary>
/// <remarks>
/// The person's half of RFC 8693 delegation: consent per person and per client, held as an OpenIddict permanent
/// authorization, the same row the consent screen writes (ADR006).
/// </remarks>
public sealed class DelegationGrants(
    IOpenIddictApplicationManager applications,
    IOpenIddictAuthorizationManager authorizations,
    IOpenIddictTokenManager tokens,
    IOptions<IdentityServerConfig> configuration)
{
    /// <summary>The client ids of every agent this person has authorised.</summary>
    /// <remarks>
    /// Only clients that may perform an exchange count, so an ordinary application with a permanent authorization of
    /// its own, such as the Portal, is not reported as allowed to act for the person.
    /// </remarks>
    public async Task<IReadOnlyList<string>> ForSubjectAsync(
        string subject,
        CancellationToken cancellationToken = default)
    {
        var granted = new List<string>();

        await foreach (var authorization in authorizations.FindBySubjectAsync(subject, cancellationToken))
        {
            if (await authorizations.GetStatusAsync(authorization, cancellationToken)
                    is not OpenIddictConstants.Statuses.Valid
                || await authorizations.GetTypeAsync(authorization, cancellationToken)
                    is not OpenIddictConstants.AuthorizationTypes.Permanent)
            {
                continue;
            }

            if (await authorizations.GetApplicationIdAsync(authorization, cancellationToken) is not { } applicationId
                || await applications.FindByIdAsync(applicationId, cancellationToken) is not { } application)
            {
                continue;
            }

            if (!await MayActAsync(application, cancellationToken))
                continue;

            if (await applications.GetClientIdAsync(application, cancellationToken) is { } clientId)
                granted.Add(clientId);
        }

        return granted;
    }

    /// <summary>
    /// What this person has authorised to act for them, and since when: the rows the account page lists.
    /// </summary>
    /// <remarks>
    /// It uses the same filter as <see cref="ForSubjectAsync"/>, so the page lists exactly what an exchange would
    /// honour. The earliest authorization per client gives the date, because granting twice is one grant.
    /// </remarks>
    public async Task<IReadOnlyList<GrantedAgent>> DetailsForSubjectAsync(
        string subject,
        CancellationToken cancellationToken = default)
    {
        var granted = new Dictionary<string, GrantedAgent>(StringComparer.Ordinal);

        await foreach (var authorization in authorizations.FindBySubjectAsync(subject, cancellationToken))
        {
            if (await authorizations.GetStatusAsync(authorization, cancellationToken)
                    is not OpenIddictConstants.Statuses.Valid
                || await authorizations.GetTypeAsync(authorization, cancellationToken)
                    is not OpenIddictConstants.AuthorizationTypes.Permanent
                || await authorizations.GetApplicationIdAsync(authorization, cancellationToken) is not { } applicationId
                || await applications.FindByIdAsync(applicationId, cancellationToken) is not { } application
                || !await MayActAsync(application, cancellationToken)
                || await applications.GetClientIdAsync(application, cancellationToken) is not { } clientId)
            {
                continue;
            }

            var since = await authorizations.GetCreationDateAsync(authorization, cancellationToken);
            if (granted.TryGetValue(clientId, out var known) && known.Since <= since)
                continue;

            granted[clientId] = new GrantedAgent(
                clientId,
                await applications.GetDisplayNameAsync(application, cancellationToken) ?? clientId,
                since);
        }

        return [.. granted.Values.OrderBy(agent => agent.Name, StringComparer.CurrentCulture)];
    }

    public async Task<bool> IsGrantedAsync(
        string subject,
        string clientId,
        CancellationToken cancellationToken = default) =>
        (await ForSubjectAsync(subject, cancellationToken))
        .Contains(clientId, StringComparer.Ordinal);

    /// <summary>Records the person's authorisation of a client, or does nothing when it is already recorded.</summary>
    /// <returns>The client's display name, so a caller can report what was authorised.</returns>
    public async Task<string?> GrantAsync(
        string subject,
        string clientId,
        CancellationToken cancellationToken = default)
    {
        var application = await applications.FindByClientIdAsync(clientId, cancellationToken);

        if (application is null || !await MayActAsync(application, cancellationToken))
            return null;

        if (await IsGrantedAsync(subject, clientId, cancellationToken))
            return await applications.GetDisplayNameAsync(application, cancellationToken) ?? clientId;

        await authorizations.CreateAsync(
            new OpenIddictAuthorizationDescriptor
            {
                ApplicationId = await applications.GetIdAsync(application, cancellationToken),
                Subject = subject,
                Status = OpenIddictConstants.Statuses.Valid,
                Type = OpenIddictConstants.AuthorizationTypes.Permanent,
                CreationDate = DateTimeOffset.UtcNow,

                // The scope the platform's own resources live behind. Named so the row is the same shape the
                // consent screen writes, which is what lets either path revoke the other's grant.
                Scopes = { "platform" }
            },
            cancellationToken);

        return await applications.GetDisplayNameAsync(application, cancellationToken) ?? clientId;
    }

    /// <summary>Withdraws the person's authorisation.</summary>
    /// <remarks>
    /// Revoked rather than deleted, so the record stays that permission was given and taken away. Tokens already issued
    /// keep their meaning until they expire; the next token is refused (ADR006).
    /// <para>
    /// Whoever signed in through a client that acts through this one is signed out of it too. Left signed in, an AI
    /// tool the person withdrew would read for them again once they agreed to another tool.
    /// </para>
    /// </remarks>
    public async Task<bool> RevokeAsync(
        string subject,
        string clientId,
        CancellationToken cancellationToken = default)
    {
        var application = await applications.FindByClientIdAsync(clientId, cancellationToken);

        if (application is null)
            return false;

        var ended = new HashSet<string?>(StringComparer.Ordinal) { await applications.GetIdAsync(application, cancellationToken) };
        foreach (var (through, _) in configuration.Value.OpenIdConnect.Applications.Where(each => each.Value.ActsThrough == clientId))
        {
            if (await applications.FindByClientIdAsync(through, cancellationToken) is { } tools)
                ended.Add(await applications.GetIdAsync(tools, cancellationToken));
        }

        var revoked = false;

        await foreach (var authorization in authorizations.FindBySubjectAsync(subject, cancellationToken))
        {
            if (!ended.Contains(await authorizations.GetApplicationIdAsync(authorization, cancellationToken)))
                continue;

            // Its refresh tokens too: the account page lists whoever holds one as signed in.
            if (await authorizations.GetIdAsync(authorization, cancellationToken) is { } authorizationId)
                await tokens.RevokeByAuthorizationIdAsync(authorizationId, cancellationToken);

            revoked |= await authorizations.TryRevokeAsync(authorization, cancellationToken);
        }

        return revoked;
    }

    /// <summary>Whether a client is one that can act for somebody at all.</summary>
    /// <remarks>
    /// Read from the token-exchange grant permission, which is what makes an exchange possible, rather than from a list
    /// of names. A client added by configuration is then covered too.
    /// </remarks>
    private async Task<bool> MayActAsync(object application, CancellationToken cancellationToken) =>
        await applications.HasPermissionAsync(
            application,
            OpenIddictConstants.Permissions.Prefixes.GrantType + OpenIddictConstants.GrantTypes.TokenExchange,
            cancellationToken);
}

/// <summary>A client a person has authorised to act for them, and since when.</summary>
public sealed record GrantedAgent(string ClientId, string Name, DateTimeOffset? Since);
