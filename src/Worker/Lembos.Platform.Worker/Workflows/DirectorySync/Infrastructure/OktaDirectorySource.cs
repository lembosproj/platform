using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Lembos.Platform.Worker.Workflows.DirectorySync.Configuration;

namespace Lembos.Platform.Worker.Workflows.DirectorySync.Infrastructure;

/// <summary>
/// An Okta group's membership, read through Okta's management API.
/// </summary>
/// <remarks>
/// The roster's group and every bound group are named by name, as Okta's groups claim carries them (ADR010). So each
/// read looks up the group's id.
/// </remarks>
internal sealed class OktaDirectorySource(
    HttpClient client,
    OktaDirectoryConfig options,
    IDirectoryCredentials credentials,
    DirectoryRoleBindingsConfig roleBindings,
    DirectoryAttributesConfig attributes,
    ILogger<OktaDirectorySource> logger) : IDirectorySource
{
    // Asked for once per read: a source lives for one activity, and the broker audits every token it issues.
    private string? _token;

    /// <summary>
    /// The statuses of someone who still works here: able to sign in now, or once they take a step themselves.
    /// </summary>
    /// <remarks>
    /// Suspended and deprovisioned users have left (ADR010). A staged user has not been activated yet, and joins when
    /// they are.
    /// </remarks>
    private static readonly HashSet<string> Members = new(StringComparer.Ordinal)
    {
        "ACTIVE", "PROVISIONED", "RECOVERY", "PASSWORD_EXPIRED", "LOCKED_OUT"
    };

    public string Name => "Okta";

    public async Task<IReadOnlyList<DirectoryMember>> ListMembersAsync(CancellationToken cancellationToken = default)
    {
        var conferred = new RoleConferrals();

        foreach (var (group, role) in roleBindings)
        {
            var found = 0;
            await foreach (var user in UsersAsync(group, notFoundIsEmpty: true, cancellationToken))
            {
                if (!IsMember(user))
                    continue;

                conferred.Confer(user.GetProperty("id").GetString()!, role);
                found++;
            }

            logger.LogInformation("{Count} member(s) of Okta group {Group} are conferred {Role}.", found, group, role);
        }

        var members = new Dictionary<string, DirectoryMember>(StringComparer.Ordinal);
        await foreach (var user in UsersAsync(options.Group, notFoundIsEmpty: false, cancellationToken))
        {
            if (IsMember(user))
                members.TryAdd(user.GetProperty("id").GetString()!, ToMember(user, conferred));
        }

        logger.LogInformation("Read {Count} members of Okta group {Group}.", members.Count, options.Group);
        return [.. members.Values];
    }

    private async IAsyncEnumerable<JsonElement> UsersAsync(
        string group,
        bool notFoundIsEmpty,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (await GroupIdAsync(group, cancellationToken) is not { } id)
        {
            if (!notFoundIsEmpty)
                throw new DirectoryRefusedException(HttpStatusCode.NotFound, $"Okta has no group named '{group}' to read the roster from.");

            logger.LogWarning("No Okta group named '{Group}'; the binding confers nothing.", group);
            yield break;
        }

        Uri? next = new(Org, $"api/v1/groups/{Uri.EscapeDataString(id)}/users?limit=200");

        while (next is not null)
        {
            if (await SendAsync(next, $"the users of group {group}", notFoundIsEmpty, cancellationToken) is not { } answered)
            {
                logger.LogWarning("No Okta group '{Group}'; the binding confers nothing.", group);
                yield break;
            }

            if (answered.Body.ValueKind is not JsonValueKind.Array)
                throw new InvalidOperationException($"Okta answered the users of group {group} with something other than a list.");

            foreach (var user in answered.Body.EnumerateArray())
                yield return user;

            next = answered.NextLink;
        }
    }

    /// <summary>The id of the group named <paramref name="name"/>, or null when Okta has none.</summary>
    /// <remarks>
    /// Okta can have two groups of one name, such as an Okta group and one imported from another directory. Nothing
    /// says which was meant, so the read refuses rather than pick one.
    /// </remarks>
    private async Task<string?> GroupIdAsync(string name, CancellationToken cancellationToken)
    {
        var search = Uri.EscapeDataString($"profile.name eq \"{name.Replace("\"", "\\\"", StringComparison.Ordinal)}\"");
        var answered = await SendAsync(new Uri(Org, $"api/v1/groups?search={search}"), $"the group named {name}",
            notFoundIsEmpty: false, cancellationToken);

        if (answered?.Body.ValueKind is not JsonValueKind.Array)
            throw new InvalidOperationException($"Okta answered a search for group {name} with something other than a list.");

        var ids = answered.Body.EnumerateArray()
            .Where(found => found.TryGetProperty("profile", out var profile)
                            && string.Equals(DirectoryJson.Text(profile, "name"), name, StringComparison.OrdinalIgnoreCase))
            .Select(found => found.GetProperty("id").GetString()!)
            .ToList();

        return ids.Count switch
        {
            0 => null,
            1 => ids[0],
            _ => throw new DirectoryRefusedException(
                HttpStatusCode.Conflict, $"Okta has {ids.Count} groups named '{name}'; rename all but one to read it.")
        };
    }

    private async Task<DirectoryPage?> SendAsync(Uri uri, string what, bool notFoundIsEmpty, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue(
            "SSWS", _token ??= await credentials.TokenAsync(organization: null, cancellationToken));
        request.Headers.Accept.ParseAdd("application/json");

        return await DirectoryHttp.SendAsync(client, request, Name, what, notFoundIsEmpty, cancellationToken);
    }

    /// <summary>The org the API belongs to, whichever of its authorization servers the sign-in entry names.</summary>
    private Uri Org => new(options.Url!.GetLeftPart(UriPartial.Authority) + "/");

    private static bool IsMember(JsonElement user) => DirectoryJson.Text(user, "status") is { } status && Members.Contains(status);

    private DirectoryMember ToMember(JsonElement user, RoleConferrals conferred)
    {
        var id = user.GetProperty("id").GetString()!;
        JsonElement? profile = user.TryGetProperty("profile", out var found) && found.ValueKind is JsonValueKind.Object
            ? found
            : null;

        var login = Field("login");
        var fullName = string.Join(' ', new[] { Field("firstName"), Field("lastName") }.OfType<string>());

        return new DirectoryMember(
            ExternalId: id,
            Email: DirectoryJson.Select(user, attributes.EmailFor(Name)) ?? login ?? $"{id}@{Org.Host}",
            DisplayName: DirectoryJson.Select(user, attributes.NameFor(Name))
                         ?? (fullName.Length > 0 ? fullName : null) ?? login ?? id,
            ProfileUrl: new Uri(Org, $"admin/user/profile/view/{id}").AbsoluteUri,
            Roles: conferred.Of(id));

        string? Field(string name) => profile is { } value ? DirectoryJson.Text(value, name) : null;
    }
}
