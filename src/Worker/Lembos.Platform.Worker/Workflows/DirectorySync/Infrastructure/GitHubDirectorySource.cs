using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Lembos.Platform.Worker.Workflows.DirectorySync.Configuration;

namespace Lembos.Platform.Worker.Workflows.DirectorySync.Infrastructure;

/// <summary>
/// Organisation membership, as GitHub reports it.
/// </summary>
/// <remarks>
/// GraphQL rather than REST: REST's member list carries only a login and a numeric id, so a name, an address or a
/// team costs one request per person. One GraphQL query returns all of it, so requests grow with pages, not people.
/// <para>
/// <b>The external id is the numeric <c>databaseId</c>, not GraphQL's node id.</b> Every account already provisioned
/// is matched by (provider, external id), so a different id would orphan every person, provision a duplicate of each
/// and archive the originals as leavers.
/// </para>
/// </remarks>
internal sealed class GitHubDirectorySource(
    HttpClient client,
    GitHubDirectoryConfig options,
    IDirectoryCredentials credentials,
    DirectoryRoleBindingsConfig roleBindings,
    DirectoryAttributesConfig attributes,
    ILogger<GitHubDirectorySource> logger) : IDirectorySource
{
    public string Name => "GitHub";

    public async Task<IReadOnlyList<DirectoryMember>> ListMembersAsync(
        CancellationToken cancellationToken = default)
    {
        // Deduplicated across organisations by external id: one person may belong to several, and counting
        // them twice would provision them twice and, worse, make the deprovisioning guard's arithmetic wrong.
        var members = new Dictionary<string, DirectoryMember>(StringComparer.Ordinal);

        foreach (var organization in options.Organizations)
        {
            foreach (var member in await ListOrganizationMembersAsync(organization, cancellationToken))
                members.TryAdd(member.ExternalId, member);
        }

        logger.LogInformation("Read {Count} distinct members from {Organizations}.",
            members.Count, string.Join(", ", options.Organizations));

        return [.. members.Values];
    }

    /// <summary>
    /// One organisation's members, enriched, plus whatever its bound teams confer on them.
    /// </summary>
    private async Task<IReadOnlyList<DirectoryMember>> ListOrganizationMembersAsync(
        string organization,
        CancellationToken cancellationToken)
    {
        var installationToken = await credentials.TokenAsync(organization, cancellationToken);

        // Teams first, so a member is built once with the roles already known. Resolving them afterwards would
        // mean either a second pass over the roster or a mutable member, and this record is deliberately not.
        var conferred = await ResolveConferredRolesAsync(organization, installationToken, cancellationToken);

        var members = new List<DirectoryMember>();
        string? cursor = null;

        // Cursor pagination, ended by hasNextPage rather than by an empty page. The full snapshot is the
        // contract — a page silently missed reads as everybody on it having left, which is the failure this
        // whole design guards against — and GitHub's connection tells us directly when there is more.
        do
        {
            var page = await QueryAsync(
                installationToken,
                MembersQuery,
                new { login = organization, cursor },
                cancellationToken);

            var connection = page.GetProperty("organization").GetProperty("membersWithRole");

            foreach (var node in connection.GetProperty("nodes").EnumerateArray())
                members.Add(ToMember(node, conferred));

            var pageInfo = connection.GetProperty("pageInfo");

            cursor = pageInfo.GetProperty("hasNextPage").GetBoolean()
                ? pageInfo.GetProperty("endCursor").GetString()
                : null;
        }
        while (cursor is not null);

        return members;
    }

    /// <summary>
    /// Which roles each member of a bound team is conferred.
    /// </summary>
    /// <remarks>
    /// Only the teams named in the bindings are queried, so the sync's cost depends on the bindings, not on how many
    /// teams the organisation has.
    /// </remarks>
    private async Task<RoleConferrals> ResolveConferredRolesAsync(
        string organization,
        string installationToken,
        CancellationToken cancellationToken)
    {
        var conferred = new RoleConferrals();

        foreach (var (team, role) in roleBindings)
        {
            string? cursor = null;
            var found = 0;

            do
            {
                var page = await QueryAsync(
                    installationToken,
                    TeamMembersQuery,
                    new { login = organization, slug = team, cursor },
                    cancellationToken);

                // Null when the organisation has no such team. Logged rather than thrown: a binding naming a
                // team that does not exist here is a misconfiguration, but refusing the whole run over it
                // would also stop the onboarding that has nothing to do with roles.
                var node = page.GetProperty("organization").GetProperty("team");

                if (node.ValueKind is JsonValueKind.Null)
                {
                    logger.LogWarning(
                        "No team '{Team}' in {Organization}; the {Role} binding confers nothing there.",
                        team, organization, role);
                    break;
                }

                var connection = node.GetProperty("members");

                foreach (var member in connection.GetProperty("nodes").EnumerateArray())
                {
                    conferred.Confer(member.GetProperty("databaseId").GetRawText(), role);
                    found++;
                }

                var pageInfo = connection.GetProperty("pageInfo");

                cursor = pageInfo.GetProperty("hasNextPage").GetBoolean()
                    ? pageInfo.GetProperty("endCursor").GetString()
                    : null;
            }
            while (cursor is not null);

            logger.LogInformation("{Count} member(s) of {Organization}/{Team} are conferred {Role}.",
                found, organization, team, role);
        }

        return conferred;
    }

    /// <remarks>
    /// GitHub returns only a member's public profile email, which is often empty. The no-reply address is the
    /// fallback: stable, unique per account, built from the numeric id, and the address GitHub itself gives commits.
    /// A real address, when there is one, replaces a no-reply address recorded earlier, because the directory owns
    /// the address (ADR010).
    /// </remarks>
    private DirectoryMember ToMember(JsonElement member, RoleConferrals conferred)
    {
        var login = member.GetProperty("login").GetString()!;
        var id = member.GetProperty("databaseId").GetRawText();

        return new DirectoryMember(
            ExternalId: id,
            Email: DirectoryJson.Select(member, attributes.EmailFor(Name)) ?? $"{id}+{login}@users.noreply.github.com",
            DisplayName: DirectoryJson.Select(member, attributes.NameFor(Name)) ?? login,
            AvatarUrl: DirectoryJson.Text(member, "avatarUrl"),
            ProfileUrl: DirectoryJson.Text(member, "url"),
            Roles: conferred.Of(id));
    }

    /// <summary>
    /// Sends one GraphQL operation and returns its <c>data</c>.
    /// </summary>
    /// <remarks>
    /// GraphQL answers most failures, rate limits included, with <b>200 and an errors array</b>. So the body's errors
    /// are checked as well as the status: a refusal read as an empty roster would archive the whole organisation.
    /// </remarks>
    private async Task<JsonElement> QueryAsync(
        string installationToken,
        string query,
        object variables,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "graphql")
        {
            Content = JsonContent.Create(new { query, variables })
        };

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", installationToken);

        using var response = await client.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);

        ThrowIfRateLimited(response, body);

        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"GitHub refused a GraphQL query: {response.StatusCode} {body}");

        var document = JsonDocument.Parse(body).RootElement;

        if (document.TryGetProperty("errors", out var errors) && errors.GetArrayLength() > 0)
        {
            // RATE_LIMITED arrives here rather than as a status code, and it is the one error worth retrying. The
            // budget is measured in points and refills when x-ratelimit-reset says; an hour, its documented window,
            // when the header is missing. Waiting less only spends attempts on the same refusal.
            if (errors.EnumerateArray().Any(error =>
                    error.TryGetProperty("type", out var type) && type.GetString() == "RATE_LIMITED"))
            {
                var wait = ResetIn(response) ?? TimeSpan.FromHours(1);
                throw new DirectoryRateLimitedException(wait,
                    $"GitHub's GraphQL point budget is exhausted; it resets in {wait:g}. {body}");
            }

            throw new InvalidOperationException($"GitHub refused a GraphQL query: {body}");
        }

        return document.GetProperty("data").Clone();
    }

    /// <summary>
    /// Everyone with a role in the organisation, enriched.
    /// </summary>
    /// <remarks>
    /// <c>membersWithRole</c> rather than <c>members</c>: the latter includes outside collaborators on the
    /// organisation's repositories, who are not members of it. Provisioning them would give platform accounts to
    /// people the organisation never employed.
    /// </remarks>
    private const string MembersQuery =
        """
        query($login: String!, $cursor: String) {
          organization(login: $login) {
            membersWithRole(first: 100, after: $cursor) {
              pageInfo { hasNextPage endCursor }
              nodes { databaseId login name email avatarUrl url }
            }
          }
        }
        """;

    private const string TeamMembersQuery =
        """
        query($login: String!, $slug: String!, $cursor: String) {
          organization(login: $login) {
            team(slug: $slug) {
              members(first: 100, after: $cursor) {
                pageInfo { hasNextPage endCursor }
                nodes { databaseId }
              }
            }
          }
        }
        """;

    /// <summary>
    /// Recognises both of GitHub's rate limits and reports how long to wait.
    /// </summary>
    /// <remarks>
    /// The <b>primary</b> limit is a request budget, reported as <c>x-ratelimit-remaining: 0</c> with a reset time.
    /// The <b>secondary</b> limit stops bursts. It arrives as 403 or 429 with <c>retry-after</c>, and the remaining
    /// count does not show it. A 403 with neither signal means the App lacks the permission or is not installed, and
    /// retrying never fixes that.
    /// </remarks>
    private static void ThrowIfRateLimited(HttpResponseMessage response, string body)
    {
        if (response.StatusCode is not (HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests))
            return;

        if (response.Headers.TryGetValues("retry-after", out var retryAfter)
            && int.TryParse(retryAfter.FirstOrDefault(), out var seconds))
        {
            throw new DirectoryRateLimitedException(TimeSpan.FromSeconds(seconds),
                $"GitHub applied a secondary rate limit; retry after {seconds}s. {body}");
        }

        var exhausted = response.Headers.TryGetValues("x-ratelimit-remaining", out var remaining)
            && remaining.FirstOrDefault() == "0";

        if (!exhausted)
            return;

        var wait = ResetIn(response) ?? TimeSpan.FromMinutes(1);

        throw new DirectoryRateLimitedException(wait, $"The GitHub request budget is exhausted; it resets in {wait:g}. {body}");
    }

    /// <summary>How long until <c>x-ratelimit-reset</c>, in Unix seconds, says the budget refills. Null when unsaid.</summary>
    private static TimeSpan? ResetIn(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("x-ratelimit-reset", out var reset)
            || !long.TryParse(reset.FirstOrDefault(), out var resetAt))
        {
            return null;
        }

        var wait = DateTimeOffset.FromUnixTimeSeconds(resetAt) - DateTimeOffset.UtcNow;
        return wait > TimeSpan.Zero ? wait : TimeSpan.FromMinutes(1);
    }
}
