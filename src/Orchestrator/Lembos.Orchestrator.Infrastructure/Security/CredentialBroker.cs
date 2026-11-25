using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Lembos.Core;
using Lembos.Core.Infrastructure;
using Lembos.Mail;
using Lembos.Orchestrator.Application.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Infrastructure.Notifications;

namespace Lembos.Orchestrator.Infrastructure.Security;

/// <summary>Turns a stored credential into what one use of it authenticates with, narrowed to that use.</summary>
/// <remarks>
/// A token or an SSH key passes through as itself. A GitHub App's private key never leaves: it mints a read-only token
/// for the one repository, for an hour (ADR018). An Entra app's or a Teams bot's client secret never leaves either: it
/// is exchanged here for a Graph token or a Bot Connector token.
/// </remarks>
internal sealed class CredentialBroker(
    CredentialSecrets secrets,
    IHttpClientFactory clients,
    GoogleTokens google,
    TimeProvider clock) : ICredentialBroker
{
    public const string HttpClientName = "credential-broker";

    private const string GraphScope = "https://graph.microsoft.com/.default";
    private const string ResourceManagerScope = "https://management.azure.com/.default";
    private const string ConnectorScope = "https://api.botframework.com/.default";

    public async Task<CredentialAccess> IssueForSourceAsync(
        Credential credential,
        BlueprintArtifactSourceType sourceType,
        string address,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(credential);

        // Asked again here, not only by whoever chose the credential: this is where the secret is read, and a caller
        // that skipped the choice must still not get one for a purpose it does not allow.
        if (credential.SourceAccessFor(sourceType) is null)
        {
            throw new CredentialRefusedException(
                VerificationStatus.Misconfigured, $"'{credential.Name}' does not open {sourceType} sources.");
        }

        var material = MaterialOf(credential);

        return credential.Identity switch
        {
            HttpsTokenIdentity https => SourceToken(credential, sourceType, material.Token!, https.Username),

            SshKeyIdentity ssh => new SshKeyAccess(
                credential.Id, credential.Name.ToString(), credential.Type.ToString(), CredentialPurpose.SourceAccess.ToString(),
                ssh.User, material.PrivateKey!, material.Passphrase, ssh.HostKeyFingerprint, sourceType.ToString()),

            GitHubAppIdentity app => await IssueInstallationTokenAsync(credential, app, sourceType, material, address, ct),

            _ => throw new CredentialRefusedException(
                VerificationStatus.Misconfigured, $"{Article.CapitalBefore(credential.Type)} credential cannot open a source.")
        };
    }

    public async Task<TokenAccess> IssueForDirectoryAsync(
        Credential credential,
        string? organization,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(credential);

        // Asked here too, for the reason source access is: this is where the secret is read.
        if (credential.Directory is null)
        {
            throw new CredentialRefusedException(
                VerificationStatus.Misconfigured, $"'{credential.Name}' is not the credential the directory is read with.");
        }

        var material = MaterialOf(credential);

        return credential.Identity switch
        {
            GitLabTokenIdentity or OktaTokenIdentity => DirectoryAccess(credential, material.Token!),

            GitHubAppIdentity app => await IssueMembersTokenAsync(
                credential,
                app,
                material,
                organization is { Length: > 0 }
                    ? organization
                    : throw new CredentialRefusedException(
                        VerificationStatus.Misconfigured, "A GitHub directory is read one organisation at a time; name it."),
                ct),

            EntraAppIdentity entra => await IssueGraphTokenAsync(credential, entra, material, ct),

            _ => throw new CredentialRefusedException(
                VerificationStatus.Misconfigured, $"{Article.CapitalBefore(credential.Type)} credential cannot read a directory.")
        };
    }

    public async Task<CredentialAccess> IssueForNotificationsAsync(Credential credential, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(credential);

        if (credential is not { Notifies: true, Identity: SlackAppIdentity or TeamsBotIdentity })
        {
            throw new CredentialRefusedException(
                VerificationStatus.Misconfigured,
                $"'{credential.Name}' is not the Slack app or the Teams bot notifications are posted with.");
        }

        var material = MaterialOf(credential);

        if (credential.Identity is not TeamsBotIdentity bot)
        {
            return new TokenAccess(credential.Id, credential.Name.ToString(), credential.Type.ToString(),
                CredentialPurpose.Notifications.ToString(), material.Token!);
        }

        var (token, expiresAt) = await EntraTokenAsync(
            bot.Authority, bot.AppId, material.Token!, ConnectorScope, TeamsApi.Bot(bot), ct);

        // Every post names the bot and its tenant, and goes to the Connector its cloud has: said here, with the token, so
        // the Worker holds none of it.
        return new TeamsBotAccess(credential.Id, credential.Name.ToString(), credential.Type.ToString(),
            CredentialPurpose.Notifications.ToString(), token, expiresAt, TeamsBotIdentity.ServiceUrl, bot.AppId, bot.TenantId);
    }

    /// <summary>
    /// A Graph token for the Teams bot that posts, used to find the person or team it posts to. It never leaves the
    /// Orchestrator, which is the only service that looks them up.
    /// </summary>
    internal async Task<string> IssueTeamsGraphTokenAsync(Credential credential, CancellationToken ct)
    {
        if (credential is not { Notifies: true, Identity: TeamsBotIdentity bot })
        {
            throw new CredentialRefusedException(
                VerificationStatus.Misconfigured, $"'{credential.Name}' is not the Teams bot notifications are posted with.");
        }

        return (await EntraTokenAsync(
            bot.Authority, bot.AppId, MaterialOf(credential).Token!, GraphScope, TeamsApi.Bot(bot), ct)).Token;
    }

    public SigningKeyAccess IssueForWebhook(Credential credential)
    {
        ArgumentNullException.ThrowIfNull(credential);

        if (credential is not SigningKeyCredential key)
        {
            throw new CredentialRefusedException(
                VerificationStatus.Misconfigured, $"'{credential.Name}' is not a webhook's signing key.");
        }

        return new SigningKeyAccess(key.Id, key.Name.ToString(), key.Type.ToString(),
            CredentialPurpose.Webhook.ToString(), MaterialOf(key).Token!,
            secrets.RetiringOf(key, clock.GetUtcNow())?.Token);
    }

    public MailRelayAccess IssueForMail(Credential credential)
    {
        ArgumentNullException.ThrowIfNull(credential);

        if (!credential.SendsMail || credential.Identity is not SmtpRelayIdentity relay)
        {
            throw new CredentialRefusedException(
                VerificationStatus.Misconfigured, $"'{credential.Name}' is not the relay the platform's mail is sent through.");
        }

        return new MailRelayAccess(credential.Id, credential.Name.ToString(), credential.Type.ToString(),
            CredentialPurpose.Mail.ToString(), relay.Url, relay.Security.ToString(), relay.Username,
            relay.Username is null ? null : MaterialOf(credential).Token);
    }

    // Every type that reaches a source or a directory holds a secret, so there is always one to read here.
    private CredentialMaterial MaterialOf(Credential credential) => secrets.Of(credential)!;

    private static TokenAccess SourceToken(
        Credential credential,
        BlueprintArtifactSourceType sourceType,
        string token,
        string? username,
        DateTimeOffset? expiresAt = null) =>
        new(credential.Id, credential.Name.ToString(), credential.Type.ToString(), CredentialPurpose.SourceAccess.ToString(),
            token, username, sourceType.ToString(), expiresAt);

    private static TokenAccess DirectoryAccess(Credential credential, string token, DateTimeOffset? expiresAt = null) =>
        new(credential.Id, credential.Name.ToString(), credential.Type.ToString(), CredentialPurpose.Directory.ToString(),
            token, ExpiresAt: expiresAt);

    // ── Its own check ──

    public async Task<CredentialIdentityProbe> IssueForIdentityCheckAsync(Credential credential, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(credential);

        var material = MaterialOf(credential);

        switch (credential.Identity)
        {
            // Asked here, where the key is: the app's signed token would let whoever held it mint a token for every
            // installation, so it never leaves to be presented somewhere else.
            case GitHubAppIdentity app:
                {
                    var found = await SendAsync<GitHubAppSummary>(
                        clients.CreateClient(HttpClientName), HttpMethod.Get, $"{app.ApiUrl.TrimEnd('/')}/app",
                        SignAppJwt(app.AppId, material.PrivateKey!), body: null, ct)
                        ?? throw Refused(VerificationStatus.Misconfigured, $"{app.ApiUrl} knows no app {app.AppId}.");

                    return CredentialIdentityProbe.Answered(
                        credential, VerificationStatus.Reachable, $"GitHub accepted the app's key, as {found.Slug}.",
                        found.Slug);
                }

            // A Graph token issued is the client secret accepted; nothing else proves it without reading something.
            case EntraAppIdentity entra:
                await IssueGraphTokenAsync(credential, entra, material, ct);

                return CredentialIdentityProbe.Answered(
                    credential, VerificationStatus.Reachable,
                    $"Entra issued the application {entra.ClientId} a token in tenant {entra.TenantId}.", entra.ClientId);

            // Asked here, for Azure Resource Manager, which is what a subscription is reached through: the secret is
            // presented to Entra by the Orchestrator alone, and a run is handed it only to sign in itself.
            case AzureServicePrincipalIdentity principal:
                {
                    var (token, _) = await EntraTokenAsync(
                        principal.Authority, principal.ClientId, material.Token!, ResourceManagerScope,
                        $"the service principal {principal.ClientId}", ct);
                    var name = EntraClaims.AppName(token) ?? await GraphAppNameAsync(principal, material.Token!, ct);

                    return CredentialIdentityProbe.Answered(
                        credential, VerificationStatus.Reachable,
                        $"Entra issued the service principal {(name is null ? principal.ClientId : $"{name} ({principal.ClientId})")} "
                        + $"a token for Azure Resource Manager in tenant {principal.TenantId}.",
                        name ?? principal.ClientId);
                }

            // Asked here, where the key is: exchanged for a token by the Orchestrator alone, as a run's session is, so the
            // key never reaches a worker.
            case GcpServiceAccountKeyIdentity key:
                await google.FromKeyAsync(key, material.Token, ct);

                return CredentialIdentityProbe.Answered(
                    credential, VerificationStatus.Reachable,
                    $"Google issued the service account {key.ServiceAccount} a token for Google Cloud.", key.ServiceAccount);

            // Asked here, as the Orchestrator's own Google identity, which is what is let impersonate the account: an
            // account that no longer trusts it is the answer, and no worker is handed a way to try.
            case GcpImpersonationIdentity impersonation:
                await google.ImpersonateAsync(impersonation, ct);

                return CredentialIdentityProbe.Answered(
                    credential, VerificationStatus.Reachable,
                    $"Google issued the Orchestrator a token as the service account {impersonation.ServiceAccount}.",
                    impersonation.ServiceAccount);

            case HttpsTokenIdentity https:
                return CredentialIdentityProbe.Presenting(credential, OwnCheckToken(credential, material.Token!, https.Username));

            case SshKeyIdentity ssh:
                return CredentialIdentityProbe.Presenting(credential, new SshKeyAccess(
                    credential.Id, credential.Name.ToString(), credential.Type.ToString(),
                    CredentialVerificationChangedDomainEvent.OwnCheck, ssh.User, material.PrivateKey!, material.Passphrase,
                    ssh.HostKeyFingerprint));

            case GitLabTokenIdentity or OktaTokenIdentity:
                return CredentialIdentityProbe.Presenting(credential, OwnCheckToken(credential, material.Token!, username: null));

            // Asked here, where its secret is, for both tokens it is ever given: the Connector's, which every post presents,
            // and Graph's, which finding a person and a team asks with — whose permissions are the half of it a secret
            // accepted says nothing about.
            case TeamsBotIdentity bot:
                {
                    await EntraTokenAsync(bot.Authority, bot.AppId, material.Token!, ConnectorScope, TeamsApi.Bot(bot), ct);
                    var graph = await EntraTokenAsync(
                        bot.Authority, bot.AppId, material.Token!, GraphScope, TeamsApi.Bot(bot), ct);

                    if (TeamsApi.MissingPermissions(TeamsApi.Roles(graph.Token)) is { Count: > 0 } missing)
                    {
                        throw Refused(
                            VerificationStatus.Misconfigured,
                            $"Microsoft accepted the bot's secret, but its app may not look people and teams up: grant it "
                            + $"Microsoft Graph's {string.Join(" and ", missing)} application permission"
                            + (missing.Count > 1 ? "s" : string.Empty) + ", and an administrator's consent.");
                    }

                    return CredentialIdentityProbe.Answered(
                        credential, VerificationStatus.Reachable,
                        "Microsoft accepted the bot's secret, and it may look people and teams up.", bot.AppId);
                }

            // Asked here, where the Orchestrator already speaks Slack to check a channel exists when one is added.
            case SlackAppIdentity:
                {
                    var answer = await SlackApi.CallAsync(
                        clients.CreateClient(SlackApi.HttpClientName), material.Token!, "auth.test",
                        new Dictionary<string, string>(), ct);

                    if (!SlackApi.IsOk(answer))
                    {
                        var error = SlackApi.Error(answer) ?? "an unknown error";
                        throw Refused(
                            SlackApi.Refusals.Contains(error) ? VerificationStatus.Unauthorized : VerificationStatus.Misconfigured,
                            $"Slack refused the app's token: {error}.");
                    }

                    var user = SlackApi.Text(answer, "user");
                    var team = SlackApi.Text(answer, "team");

                    return CredentialIdentityProbe.Answered(
                        credential, VerificationStatus.Reachable, $"Slack accepted the app's token, as {user} in {team}.",
                        $"{user} in {team}");
                }

            // Asked here as a message would be sent, and nothing sent: connected with the protection it is reached with,
            // and signed in with its login.
            case SmtpRelayIdentity relay:
                return await ProbeRelayAsync(credential, relay, relay.Username is null ? null : material.Token, ct);

            // Nobody to ask: a signing key is proved by its endpoint accepting what it signed, which the webhook records
            // (ADR020).
            case SigningKeyIdentity:
                return CredentialIdentityProbe.Answered(
                    credential, VerificationStatus.Unknown,
                    "Nothing issued it to ask: the webhook it signs for says whether it works.");

            default:
                throw Refused(
                    VerificationStatus.Misconfigured,
                    $"{Article.CapitalBefore(credential.Type)} credential is checked with a session for it, which the session broker issues.");
        }
    }

    // Under the 10 seconds the Worker's call gets for each attempt (the standard resilience handler), so the check
    // says which step of the connection stopped instead of reading "canceled".
    private static readonly TimeSpan RelayProbePatience = TimeSpan.FromSeconds(8);

    private static async Task<CredentialIdentityProbe> ProbeRelayAsync(
        Credential credential,
        SmtpRelayIdentity relay,
        string? password,
        CancellationToken ct)
    {
        bool offersLogin;

        try
        {
            offersLogin = await MailTransport.ProbeAsync(
                MailRelay.At(relay.Url, relay.Security, relay.Username, password), RelayProbePatience, ct);
        }
        catch (MailRelayTimeoutException slow)
        {
            throw Refused(VerificationStatus.Unreachable, $"The relay at {relay.Url} did not answer in time. {slow.Message}");
        }
        catch (MailKit.Security.AuthenticationException refused)
        {
            throw Refused(VerificationStatus.Unauthorized, $"The relay at {relay.Url} refused the login {relay.Username}: {refused.Message}");
        }
        catch (MailKit.Security.SslHandshakeException failed)
        {
            throw Refused(VerificationStatus.Misconfigured, $"The relay at {relay.Url} could not be reached over TLS: {failed.Message}");
        }
        catch (NotSupportedException unsupported)
        {
            // MailKit's answer to a relay that cannot upgrade a connection it was told to: StartTls is refused, not dropped.
            throw Refused(VerificationStatus.Misconfigured, $"The relay at {relay.Url} cannot be reached as {relay.Security}: {unsupported.Message}");
        }
        catch (MailKit.Net.Smtp.SmtpCommandException refused)
        {
            throw Refused(VerificationStatus.Misconfigured, $"The relay at {relay.Url} refused: {refused.Message}");
        }
        catch (Exception unreachable) when (unreachable is System.Net.Sockets.SocketException or IOException
                                                or TimeoutException or MailKit.Net.Smtp.SmtpProtocolException)
        {
            throw Refused(VerificationStatus.Unreachable, $"The relay at {relay.Url} could not be reached: {unreachable.Message}");
        }

        var answer = relay.Username is { } username
            ? $"The relay at {relay.Url} accepted the login, as {username}."
            : offersLogin
                ? $"The relay at {relay.Url} took the connection without a login, though it offers one."
                : $"The relay at {relay.Url} took the connection; it asks for no login.";

        return CredentialIdentityProbe.Answered(credential, VerificationStatus.Reachable, answer, relay.Username ?? relay.Url);
    }

    private static TokenAccess OwnCheckToken(Credential credential, string token, string? username) =>
        new(credential.Id, credential.Name.ToString(), credential.Type.ToString(),
            CredentialVerificationChangedDomainEvent.OwnCheck, token, username);

    private sealed record GitHubAppSummary([property: JsonPropertyName("slug")] string Slug);

    // ── GitHub Apps ──

    /// <summary>
    /// A token for the app's installation in <paramref name="organization"/>, narrowed to reading its members. Whatever
    /// else the app may do, the directory sync is given only the member list.
    /// </summary>
    private async Task<TokenAccess> IssueMembersTokenAsync(
        Credential credential,
        GitHubAppIdentity app,
        CredentialMaterial material,
        string organization,
        CancellationToken ct)
    {
        var api = app.ApiUrl.TrimEnd('/');
        var client = clients.CreateClient(HttpClientName);
        var jwt = SignAppJwt(app.AppId, material.PrivateKey!);

        var installation = await SendAsync<Installation>(
            client, HttpMethod.Get, $"{api}/orgs/{Uri.EscapeDataString(organization)}/installation", jwt, body: null, ct)
            ?? throw Refused(
                VerificationStatus.Unauthorized,
                $"The GitHub App is not installed for '{organization}'. Install it there, with read access to members.");

        var token = await SendAsync<InstallationToken>(
            client, HttpMethod.Post, $"{api}/app/installations/{installation.Id}/access_tokens", jwt,
            body: new { permissions = new { members = "read" } }, ct)
            ?? throw Refused(
                VerificationStatus.Unauthorized,
                $"The GitHub App's installation for '{organization}' was removed while the token was being issued.");

        return DirectoryAccess(credential, token.Token, token.ExpiresAt);
    }

    // ── Entra apps ──

    /// <summary>
    /// A Graph token for the application. The directory sync needs its Graph application permissions to include
    /// <c>GroupMember.Read.All</c> and <c>User.Read.All</c>.
    /// </summary>
    private async Task<TokenAccess> IssueGraphTokenAsync(
        Credential credential,
        EntraAppIdentity entra,
        CredentialMaterial material,
        CancellationToken ct)
    {
        var (token, expiresAt) = await EntraTokenAsync(
            entra.Authority, entra.ClientId, material.Token!, GraphScope, $"the application {entra.ClientId}", ct);

        return DirectoryAccess(credential, token, expiresAt);
    }

    /// <summary>
    /// The service principal's app name, read from a token Entra issues it for Microsoft Graph. Null when Entra puts no
    /// name in the token, or issues no token.
    /// </summary>
    /// <remarks>
    /// Graph itself gives an app's name only to an app granted <c>Application.Read.All</c>, which is more than a
    /// principal that builds in a subscription should hold for a label. The name is only shown, so a refusal here does
    /// not change the check's answer.
    /// </remarks>
    private async Task<string?> GraphAppNameAsync(
        AzureServicePrincipalIdentity principal,
        string secret,
        CancellationToken ct)
    {
        try
        {
            var (token, _) = await EntraTokenAsync(
                principal.Authority, principal.ClientId, secret, GraphScope, $"the service principal {principal.ClientId}", ct);

            return EntraClaims.AppName(token);
        }
        catch (CredentialRefusedException)
        {
            return null;
        }
    }

    /// <summary>
    /// A token Entra issues an application for <paramref name="scope"/>, by the client-credentials grant. This is the
    /// only exchange that an Entra app's, a Teams bot's or a service principal's client secret is ever presented in.
    /// </summary>
    /// <param name="who">The application, as a refusal names it.</param>
    private async Task<(string Token, DateTimeOffset ExpiresAt)> EntraTokenAsync(
        string authority,
        string clientId,
        string secret,
        string scope,
        string who,
        CancellationToken ct)
    {
        var client = clients.CreateClient(HttpClientName);
        var endpoint = $"{authority}/oauth2/v2.0/token";

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = clientId,
                ["client_secret"] = secret,
                ["scope"] = scope
            })
        };

        HttpResponseMessage response;

        try
        {
            response = await client.SendAsync(request, ct);
        }
        catch (HttpRequestException error)
        {
            throw Refused(VerificationStatus.Unreachable, $"Entra did not answer: {error.Message}");
        }

        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(ct);

            if (!response.IsSuccessStatusCode)
            {
                // Entra's error_description names the cause — an expired secret, an unknown client — and carries no secret.
                throw Refused(
                    (int)response.StatusCode is 400 or 401 ? VerificationStatus.Unauthorized : VerificationStatus.Misconfigured,
                    $"Entra refused {who}: {EntraError(body)}");
            }

            var token = JsonSerializer.Deserialize<EntraToken>(body)
                ?? throw Refused(VerificationStatus.Misconfigured, "Entra answered with nothing.");

            return (token.AccessToken, clock.GetUtcNow().AddSeconds(token.ExpiresIn));
        }
    }

    private static string EntraError(string body)
    {
        try
        {
            var root = JsonDocument.Parse(body).RootElement;
            return root.TryGetProperty("error_description", out var description)
                ? description.GetString()?.Split('\n', '\r')[0] ?? body
                : root.GetProperty("error").GetString() ?? body;
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return body.Length > 200 ? body[..200] : body;
        }
    }

    private sealed record EntraToken(
        [property: JsonPropertyName("access_token")] string AccessToken,
        [property: JsonPropertyName("expires_in")] int ExpiresIn);

    private async Task<CredentialAccess> IssueInstallationTokenAsync(
        Credential credential,
        GitHubAppIdentity app,
        BlueprintArtifactSourceType sourceType,
        CredentialMaterial material,
        string address,
        CancellationToken ct)
    {
        var api = app.ApiUrl.TrimEnd('/');
        var (owner, repository) = SourceAddress.OwnerAndRepository(address);
        var client = clients.CreateClient(HttpClientName);
        var jwt = SignAppJwt(app.AppId, material.PrivateKey!);

        // The installation is found per owner rather than stored, which is what lets one credential cover every
        // organisation the app is installed in — and a new one the moment the app is installed there.
        var installation = await SendAsync<Installation>(
            client,
            HttpMethod.Get,
            repository is null
                ? $"{api}/orgs/{Uri.EscapeDataString(owner)}/installation"
                : $"{api}/repos/{Uri.EscapeDataString(owner)}/{Uri.EscapeDataString(repository)}/installation",
            jwt,
            body: null,
            ct) ?? throw Refused(
                VerificationStatus.Unauthorized,
                $"The GitHub App is not installed for '{owner}'"
                + (repository is null ? "." : $", or cannot see '{repository}'.")
                + " Install it there, with read access to contents.");

        var tokens = $"{api}/app/installations/{installation.Id}/access_tokens";
        var readOnly = new { contents = "read" };

        // Narrowed to the one repository and to reading it: whatever the app may do elsewhere, this token can only
        // fetch the module or chart it was issued for.
        InstallationToken? token;

        try
        {
            token = await SendAsync<InstallationToken>(
                client, HttpMethod.Post, tokens, jwt,
                body: repository is null
                    ? new { permissions = readOnly }
                    : new { repositories = new[] { repository }, permissions = readOnly },
                ct);
        }
        catch (GitHubRefusal refusal) when (repository is not null
            && (refusal.HttpStatus == HttpStatusCode.UnprocessableEntity || (int)refusal.HttpStatus >= 500))
        {
            // GitHub has been seen answering a repository-scoped request with a 500 and no body for a repository the
            // installation plainly reaches. The installation-wide token is still read-only on contents — wider in
            // which repositories, never in what it may do — so a fetch is not lost to it.
            token = await SendAsync<InstallationToken>(
                client, HttpMethod.Post, tokens, jwt, body: new { permissions = readOnly }, ct);
        }

        if (token is null)
        {
            throw Refused(
                VerificationStatus.Unauthorized,
                $"The GitHub App's installation for '{owner}' was removed while the token was being issued.");
        }

        return SourceToken(credential, sourceType, token.Token, "x-access-token", token.ExpiresAt);
    }

    /// <summary>One GitHub API call: its answer, null for a 404, or a refusal saying what GitHub said.</summary>
    private static async Task<T?> SendAsync<T>(
        HttpClient client,
        HttpMethod method,
        string url,
        string jwt,
        object? body,
        CancellationToken ct) where T : class
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", jwt);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.UserAgent.ParseAdd("lembos");
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");

        // A body with a length rather than a chunked stream, which is what every GitHub client sends.
        if (body is not null)
            request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

        HttpResponseMessage response;

        try
        {
            response = await client.SendAsync(request, ct);
        }
        catch (HttpRequestException error)
        {
            throw Refused(VerificationStatus.Unreachable, $"GitHub's API did not answer: {error.Message}");
        }

        using (response)
        {
            if (response.IsSuccessStatusCode)
            {
                return await response.Content.ReadFromJsonAsync<T>(ct)
                    ?? throw Refused(VerificationStatus.Misconfigured, "GitHub answered with nothing.");
            }

            if (response.StatusCode == HttpStatusCode.NotFound)
                return null;

            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                throw Refused(
                    VerificationStatus.Unauthorized,
                    "GitHub refused the app's signature. The app id or the private key is wrong, or the key was revoked.");
            }

            var detail = Message(await response.Content.ReadAsStringAsync(ct));
            var requestId = response.Headers.TryGetValues("X-GitHub-Request-Id", out var ids) ? ids.FirstOrDefault() : null;

            throw new GitHubRefusal(
                response.StatusCode,
                $"GitHub answered {(int)response.StatusCode} to {method} {new Uri(url).AbsolutePath}"
                + (detail.Length > 0 ? $": {detail}" : ".")
                + (requestId is null ? string.Empty : $" (GitHub request {requestId})"));
        }
    }

    private static CredentialRefusedException Refused(VerificationStatus status, string message) => new(status, message);

    /// <summary>
    /// A GitHub answer the broker may still recover from. It becomes the refusal a caller sees if the broker does not.
    /// </summary>
    private sealed class GitHubRefusal(HttpStatusCode status, string message)
        : CredentialRefusedException(VerificationStatus.Misconfigured, message)
    {
        public HttpStatusCode HttpStatus { get; } = status;
    }

    /// <summary>
    /// The short-lived JWT an app signs to act as itself. It is issued a minute in the past to allow for clock drift,
    /// and is valid for nine minutes from now, under GitHub's ten-minute limit.
    /// </summary>
    private string SignAppJwt(string appId, string privateKeyPem)
    {
        var now = clock.GetUtcNow().ToUnixTimeSeconds();

        var header = Base64Url(JsonSerializer.SerializeToUtf8Bytes(new { alg = "RS256", typ = "JWT" }));
        var payload = Base64Url(JsonSerializer.SerializeToUtf8Bytes(new { iat = now - 60, exp = now + 540, iss = appId }));
        var signed = $"{header}.{payload}";

        using var rsa = RSA.Create();

        try
        {
            rsa.ImportFromPem(privateKeyPem);
        }
        catch (ArgumentException error)
        {
            // .NET's own message suggests a file path was given; a key that lost its last characters on the way into a
            // secret is the likelier cause, and the one worth naming.
            throw new CredentialRefusedException(
                VerificationStatus.Misconfigured,
                privateKeyPem.Contains("-----BEGIN ", StringComparison.Ordinal) && !PemEncoding.TryFind(privateKeyPem, out _)
                    ? "The GitHub App's private key has a BEGIN line but no END line that matches it: it was probably "
                      + "cut short when it was copied. Set it again from the .pem file GitHub gave you."
                    : $"The GitHub App's private key is not a PEM RSA key: {error.Message}");
        }

        var signature = rsa.SignData(Encoding.ASCII.GetBytes(signed), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

        return $"{signed}.{Base64Url(signature)}";
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string Message(string body)
    {
        try
        {
            return JsonDocument.Parse(body).RootElement.GetProperty("message").GetString() ?? body;
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return body.Length > 200 ? body[..200] : body;
        }
    }

    private sealed record Installation([property: JsonPropertyName("id")] long Id);

    private sealed record InstallationToken(
        [property: JsonPropertyName("token")] string Token,
        [property: JsonPropertyName("expires_at")] DateTimeOffset ExpiresAt);
}
