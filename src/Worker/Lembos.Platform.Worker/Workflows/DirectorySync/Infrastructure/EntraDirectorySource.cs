using System.Net.Http.Headers;
using System.Text.Json;
using Lembos.Platform.Worker.Workflows.DirectorySync.Configuration;

namespace Lembos.Platform.Worker.Workflows.DirectorySync.Infrastructure;

/// <summary>
/// A Microsoft Entra ID group's membership, read through Microsoft Graph.
/// </summary>
/// <remarks>
/// <c>transitiveMembers</c>, cast to users, rather than <c>members</c>: reading only direct members would leave out
/// everyone in a nested group, and then archive them. The external id is the object id, which the sign-in presents
/// as <c>oid</c> (ADR010).
/// </remarks>
internal sealed class EntraDirectorySource(
    HttpClient client,
    EntraDirectoryConfig options,
    IDirectoryCredentials credentials,
    DirectoryRoleBindingsConfig roleBindings,
    DirectoryAttributesConfig attributes,
    ILogger<EntraDirectorySource> logger) : IDirectorySource
{
    /// <summary>
    /// The fields asked for: the ones every member needs, and the first segment of each attribute path. Graph returns
    /// only what <c>$select</c> asks for, so a chosen field that is not asked for would never arrive.
    /// </summary>
    private string Select =>
        string.Join(',', new[] { "id", "displayName", "mail", "userPrincipalName", "accountEnabled" }
            .Concat(attributes.EmailFor(Name).Concat(attributes.NameFor(Name)).Select(path => path.Split('.')[0]))
            .Distinct(StringComparer.Ordinal));

    public string Name => "Entra";

    public async Task<IReadOnlyList<DirectoryMember>> ListMembersAsync(CancellationToken cancellationToken = default)
    {
        // The broker's Graph token, obtained from the directory's Entra app credential: its secret stays there (ADR018).
        var token = await credentials.TokenAsync(organization: null, cancellationToken);
        var conferred = new RoleConferrals();

        foreach (var (group, role) in roleBindings)
        {
            var found = 0;
            await foreach (var user in UsersAsync(token, group, notFoundIsEmpty: true, cancellationToken))
            {
                if (user.TryGetProperty("accountEnabled", out var enabled) && enabled.ValueKind is JsonValueKind.False)
                    continue;

                conferred.Confer(user.GetProperty("id").GetString()!, role);
                found++;
            }

            logger.LogInformation("{Count} member(s) of Entra group {Group} are conferred {Role}.", found, group, role);
        }

        var members = new Dictionary<string, DirectoryMember>(StringComparer.Ordinal);
        await foreach (var user in UsersAsync(token, options.Group, notFoundIsEmpty: false, cancellationToken))
        {
            if (user.TryGetProperty("accountEnabled", out var enabled) && enabled.ValueKind is JsonValueKind.False)
                continue;

            var id = user.GetProperty("id").GetString()!;
            var principalName = DirectoryJson.Text(user, "userPrincipalName");

            members.TryAdd(id, new DirectoryMember(
                ExternalId: id,
                // The mailbox where there is one; the sign-in name otherwise, which in most tenants is an address.
                Email: DirectoryJson.Select(user, attributes.EmailFor(Name)) ?? principalName ?? $"{id}@entra.invalid",
                DisplayName: DirectoryJson.Select(user, attributes.NameFor(Name)) ?? principalName ?? id,
                Roles: conferred.Of(id)));
        }

        logger.LogInformation("Read {Count} members of Entra group {Group}.", members.Count, options.Group);
        return [.. members.Values];
    }

    /// <summary>Every user in <paramref name="group"/>, nested groups' included, page by page.</summary>
    /// <remarks>
    /// The cast to users needs Graph's advanced query, which <c>ConsistencyLevel: eventual</c> and <c>$count</c>
    /// turn on. A missing bound group confers nothing. The roster's own group is never allowed to be missing.
    /// </remarks>
    private async IAsyncEnumerable<JsonElement> UsersAsync(
        string token,
        string group,
        bool notFoundIsEmpty,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        Uri? next = new(
            $"groups/{Uri.EscapeDataString(group)}/transitiveMembers/microsoft.graph.user?$select={Select}&$top=999&$count=true",
            UriKind.Relative);

        while (next is not null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, next);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Headers.Add("ConsistencyLevel", "eventual");

            if (await DirectoryHttp.SendAsync(client, request, "Microsoft Graph", $"the members of group {group}",
                    notFoundIsEmpty, cancellationToken) is not { } answered)
            {
                logger.LogWarning("No Entra group '{Group}'; the binding confers nothing.", group);
                yield break;
            }

            if (!answered.Body.TryGetProperty("value", out var users) || users.ValueKind is not JsonValueKind.Array)
                throw new InvalidOperationException($"Microsoft Graph answered the members of group {group} without a list.");

            foreach (var user in users.EnumerateArray())
                yield return user;

            next = DirectoryJson.Text(answered.Body, "@odata.nextLink") is { } link ? new Uri(link) : null;
        }
    }
}
