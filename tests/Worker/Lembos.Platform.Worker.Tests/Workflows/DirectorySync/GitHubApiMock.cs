using System.Net;
using System.Text;
using System.Text.Json;
using Lembos.Platform.Worker.Workflows.DirectorySync.Configuration;
using Lembos.Platform.Worker.Workflows.DirectorySync.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lembos.Platform.Worker.Tests.Workflows.DirectorySync;

/// <summary>
/// A stand-in for GitHub's API.
/// </summary>
/// <remarks>
/// A message handler rather than a local server: there is no port to allocate, nothing to wait for, and the
/// test can assert on the requests themselves. It answers what the adapter actually calls — two REST endpoints
/// for the App's own auth, and the GraphQL endpoint for everything about people — and can be told to fail in
/// the specific ways GitHub fails, which is the half the live test against a real organisation cannot reach.
/// Rate limits and truncated pages do not happen on demand.
/// <para>
/// The GraphQL half pages <b>by cursor</b>, as the real one does. That is the point of it being here: a mock
/// that returned everything in one response would let a paging bug through, and a page missed from a snapshot
/// reads as everybody on it having left.
/// </para>
/// </remarks>
internal sealed class GitHubApiMock : HttpMessageHandler
{
    /// <summary>One member of an organisation, as much of them as GitHub would return.</summary>
    internal sealed record Member(
        string Id,
        string Login,
        string? Name = null,
        string? Email = null,
        string? AvatarUrl = null,
        string? ProfileUrl = null);

    private readonly Dictionary<string, List<Member>> _organizations = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Team slug to the external ids of its members, per organisation.</summary>
    private readonly Dictionary<string, Dictionary<string, List<string>>> _teams =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>How many members one page returns. Small, so paging is exercised without a large fixture.</summary>
    private const int PageSize = 100;

    /// <summary>Every request the adapter made, in order, for assertions about how it called.</summary>
    public List<HttpRequestMessage> Requests { get; } = [];

    /// <summary>When set, the next GraphQL call answers with this instead.</summary>
    public HttpResponseMessage? MemberListFailure { get; set; }

    public GitHubApiMock WithOrganization(string name, params Member[] members)
    {
        _organizations[name] = [.. members];
        return this;
    }

    /// <summary>The short form, for tests that care about nothing but identity.</summary>
    public GitHubApiMock WithOrganization(string name, params (string Id, string Login)[] members) =>
        WithOrganization(name, [.. members.Select(member => new Member(member.Id, member.Login))]);

    public GitHubApiMock WithTeam(string organization, string slug, params string[] memberIds)
    {
        if (!_teams.TryGetValue(organization, out var teams))
            _teams[organization] = teams = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        teams[slug] = [.. memberIds];
        return this;
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        Requests.Add(request);

        var path = request.RequestUri!.AbsolutePath;

        if (path.EndsWith("/graphql", StringComparison.Ordinal))
        {
            if (MemberListFailure is { } failure)
            {
                MemberListFailure = null;
                return failure;
            }

            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            var operation = JsonDocument.Parse(body).RootElement;
            var variables = operation.GetProperty("variables");

            var organization = variables.GetProperty("login").GetString()!;
            var cursor = Cursor(variables);

            return variables.TryGetProperty("slug", out var slug) && slug.ValueKind is JsonValueKind.String
                ? TeamMembers(organization, slug.GetString()!, cursor)
                : Members(organization, cursor);
        }

        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    /// <summary>
    /// A page of <c>membersWithRole</c>.
    /// </summary>
    /// <remarks>
    /// The cursor is the number already returned, which is the simplest thing that behaves like an opaque
    /// one: the adapter may not interpret it, only send it back.
    /// </remarks>
    private HttpResponseMessage Members(string organization, int cursor)
    {
        var all = _organizations.TryGetValue(organization, out var members) ? members : [];
        var page = all.Skip(cursor).Take(PageSize).ToList();

        var nodes = string.Join(",", page.Select(member => $$"""
            {
              "databaseId": {{member.Id}},
              "login": "{{member.Login}}",
              "name": {{Nullable(member.Name)}},
              "email": {{Nullable(member.Email)}},
              "avatarUrl": {{Nullable(member.AvatarUrl)}},
              "url": {{Nullable(member.ProfileUrl)}}
            }
            """));

        return Json($$"""
            {
              "data": {
                "organization": {
                  "membersWithRole": {
                    "pageInfo": {{PageInfo(cursor + page.Count, all.Count)}},
                    "nodes": [{{nodes}}]
                  }
                }
              }
            }
            """);
    }

    private HttpResponseMessage TeamMembers(string organization, string slug, int cursor)
    {
        var teams = _teams.TryGetValue(organization, out var known)
            ? known
            : new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        // Null, exactly as GitHub answers for a team that does not exist — the case a binding naming a
        // mistyped slug produces, and one the adapter has to survive rather than throw over.
        if (!teams.TryGetValue(slug, out var memberIds))
            return Json("""{"data": {"organization": {"team": null}}}""");

        var page = memberIds.Skip(cursor).Take(PageSize).ToList();
        var nodes = string.Join(",", page.Select(id => $$"""{"databaseId": {{id}}}"""));

        return Json($$"""
            {
              "data": {
                "organization": {
                  "team": {
                    "members": {
                      "pageInfo": {{PageInfo(cursor + page.Count, memberIds.Count)}},
                      "nodes": [{{nodes}}]
                    }
                  }
                }
              }
            }
            """);
    }

    private static int Cursor(JsonElement variables) =>
        variables.TryGetProperty("cursor", out var cursor)
        && cursor.ValueKind is JsonValueKind.String
        && int.TryParse(cursor.GetString(), out var position)
            ? position
            : 0;

    private static string PageInfo(int returned, int total) =>
        returned < total
            ? $$"""{"hasNextPage": true, "endCursor": "{{returned}}"}"""
            : """{"hasNextPage": false, "endCursor": null}""";

    private static string Nullable(string? value) =>
        value is null ? "null" : JsonSerializer.Serialize(value);

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };

    /// <summary>The broker, as the adapter sees it: which organisations it was asked to read.</summary>
    public IssuedDirectoryTokens Tokens { get; } = new();

    /// <summary>Builds the adapter over this mock, handed tokens as the broker would issue them.</summary>
    public GitHubDirectorySource Source(string organizations, Dictionary<string, string>? roleBindings = null)
    {
        var options = new GitHubDirectoryConfig { Enabled = true, Organization = organizations };
        var bindings = new DirectoryRoleBindingsConfig(roleBindings ?? []);
        var client = new HttpClient(this) { BaseAddress = new Uri("https://api.github.com/") };

        return new GitHubDirectorySource(
            client, options, Tokens, bindings, new DirectoryAttributesConfig(), NullLogger<GitHubDirectorySource>.Instance);
    }
}
