using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Lembos.Platform.Worker.Workflows.DirectorySync.Configuration;

namespace Lembos.Platform.Worker.Workflows.DirectorySync.Infrastructure;

/// <summary>
/// A GitLab group's membership, as GitLab reports it.
/// </summary>
/// <remarks>
/// <c>members/all</c> rather than <c>members</c>: the group's effective membership, including members inherited from
/// parent groups and given by invited groups. That is who GitLab itself lets in (ADR010).
/// </remarks>
internal sealed partial class GitLabDirectorySource(
    HttpClient client,
    GitLabDirectoryConfig options,
    IDirectoryCredentials credentials,
    DirectoryRoleBindingsConfig roleBindings,
    DirectoryAttributesConfig attributes,
    ILogger<GitLabDirectorySource> logger) : IDirectorySource
{
    private const int PageSize = 100;

    // Asked for once per read: a source lives for one activity, and the broker audits every token it issues.
    private string? _token;

    public string Name => "GitLab";

    public async Task<IReadOnlyList<DirectoryMember>> ListMembersAsync(CancellationToken cancellationToken = default)
    {
        var conferred = await ResolveConferredRolesAsync(cancellationToken);

        var members = new Dictionary<string, DirectoryMember>(StringComparer.Ordinal);
        await foreach (var member in MembersAsync(options.Group, notFoundIsEmpty: false, cancellationToken))
        {
            if (IsPerson(member))
                members.TryAdd(member.GetProperty("id").GetRawText(), ToMember(member, conferred));
        }

        logger.LogInformation("Read {Count} members of GitLab group {Group}.", members.Count, options.Group);
        return [.. members.Values];
    }

    /// <summary>
    /// Which roles each member of a bound group is conferred. A binding names a group by its full path, usually a
    /// subgroup such as <c>acme/platform-admins</c>.
    /// </summary>
    private async Task<RoleConferrals> ResolveConferredRolesAsync(CancellationToken cancellationToken)
    {
        var conferred = new RoleConferrals();

        foreach (var (group, role) in roleBindings)
        {
            var found = 0;
            await foreach (var member in MembersAsync(group, notFoundIsEmpty: true, cancellationToken))
            {
                if (!IsPerson(member))
                    continue;

                conferred.Confer(member.GetProperty("id").GetRawText(), role);
                found++;
            }

            logger.LogInformation("{Count} member(s) of GitLab group {Group} are conferred {Role}.", found, group, role);
        }

        return conferred;
    }

    /// <summary>
    /// Every member of <paramref name="group"/>, page by page; nothing for a missing group when
    /// <paramref name="notFoundIsEmpty"/>.
    /// </summary>
    /// <remarks>
    /// A missing bound group is logged and confers nothing, so a wrong binding does not stop onboarding. The roster's
    /// own group is never allowed to be missing: read as empty, it would mean everyone had left.
    /// </remarks>
    private async IAsyncEnumerable<JsonElement> MembersAsync(
        string group,
        bool notFoundIsEmpty,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var page = "1";

        while (page is not null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"groups/{Uri.EscapeDataString(group)}/members/all?per_page={PageSize}&page={page}");
            request.Headers.Add("PRIVATE-TOKEN", _token ??= await credentials.TokenAsync(organization: null, cancellationToken));

            if (await DirectoryHttp.SendAsync(client, request, Name, $"the members of {group}", notFoundIsEmpty,
                    cancellationToken) is not { } answered)
            {
                logger.LogWarning("No GitLab group '{Group}'; the binding confers nothing.", group);
                yield break;
            }

            if (answered.Body.ValueKind is not JsonValueKind.Array)
                throw new InvalidOperationException($"GitLab answered the members of {group} with something other than a list.");

            foreach (var member in answered.Body.EnumerateArray())
                yield return member;

            page = NextPage(answered, answered.Body.GetArrayLength(), page);
        }
    }

    /// <summary>
    /// The page after <paramref name="current"/>: GitLab's <c>x-next-page</c>, empty on the last page.
    /// </summary>
    /// <remarks>
    /// Where something between here and GitLab strips the header, a full page means another follows, and a shorter one
    /// ends the read. That costs one request more than needed at worst, never a roster cut short.
    /// </remarks>
    private static string? NextPage(DirectoryPage answered, int count, string current) =>
        answered.Headers.TryGetValues("x-next-page", out var values)
            ? values.FirstOrDefault() is { Length: > 0 } next ? next : null
            : count >= PageSize
                ? (int.Parse(current, CultureInfo.InvariantCulture) + 1).ToString(CultureInfo.InvariantCulture)
                : null;

    /// <summary>
    /// Whether a member is a person still allowed in: active, and not one of the accounts GitLab makes for tokens.
    /// </summary>
    /// <remarks>
    /// GitLab lists the bot users behind project and group access tokens, and its service accounts, as members like
    /// any other, and marks them only by username. Provisioning them would give a token a person's account.
    /// </remarks>
    private static bool IsPerson(JsonElement member) =>
        DirectoryJson.Text(member, "state") is "active"
        && DirectoryJson.Text(member, "username") is { } username
        && !BotUsername().IsMatch(username);

    [GeneratedRegex(@"^(?:(?:project|group)_\d+_bot(?:_|$)|service_account_)", RegexOptions.CultureInvariant)]
    private static partial Regex BotUsername();

    /// <remarks>
    /// GitLab returns an address only for its enterprise users, and only to the group's owners. Otherwise the no-reply
    /// address is used, as for GitHub. It is stable, unique per account, built from the numeric id, and the address
    /// GitLab itself uses for web commits.
    /// </remarks>
    private DirectoryMember ToMember(JsonElement member, RoleConferrals conferred)
    {
        var id = member.GetProperty("id").GetRawText();
        var username = DirectoryJson.Text(member, "username")!;

        return new DirectoryMember(
            ExternalId: id,
            Email: DirectoryJson.Select(member, attributes.EmailFor(Name))
                   ?? $"{id}-{username}@users.noreply.{options.Url.Host}",
            DisplayName: DirectoryJson.Select(member, attributes.NameFor(Name)) ?? username,
            AvatarUrl: DirectoryJson.Text(member, "avatar_url"),
            ProfileUrl: DirectoryJson.Text(member, "web_url"),
            Roles: conferred.Of(id));
    }
}
