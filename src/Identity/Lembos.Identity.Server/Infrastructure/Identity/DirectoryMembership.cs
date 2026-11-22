using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Json;
using Lembos.Core.Organization;
using Lembos.Identity.Server.Configuration;
using Microsoft.Extensions.Options;

namespace Lembos.Identity.Server.Infrastructure.Identity;

/// <summary>What a sign-in says of whether the person is one of the directory's members.</summary>
internal enum MembershipAnswer
{
    Member,
    NotMember,

    /// <summary>The sign-in could not say: no claim, too many groups to list, or the check failing.</summary>
    Unknown
}

/// <param name="Reason">
/// For <see cref="MembershipAnswer.NotMember"/>, what the person is told; for <see cref="MembershipAnswer.Unknown"/>,
/// what is logged for the administrators, since it is theirs to fix.
/// </param>
internal sealed record Membership(MembershipAnswer Answer, string? Reason = null)
{
    public static Membership Member { get; } = new(MembershipAnswer.Member);

    public static Membership NotMember(string reason) => new(MembershipAnswer.NotMember, reason);

    public static Membership Unknown(string reason) => new(MembershipAnswer.Unknown, reason);

    // Carried from the provider's callback to the sign-in page on the external cookie, which is protected, so neither
    // can be set by whoever holds it.
    internal const string AnswerClaim = "lembos_membership";
    internal const string ReasonClaim = "lembos_membership_reason";

    /// <summary>
    /// The answer the callback recorded, or null when this sign-in was not the directory's to answer.
    /// </summary>
    public static Membership? From(ClaimsPrincipal principal) =>
        Enum.TryParse<MembershipAnswer>(principal.FindFirstValue(AnswerClaim), out var answer)
            ? new Membership(answer, principal.FindFirstValue(ReasonClaim))
            : null;
}

/// <summary>
/// Asks a sign-in through the directory's provider whether the person is still a member, from what the person's own
/// sign-in carries.
/// </summary>
/// <remarks>
/// Only an answer that cannot be wrong refuses. A provider that is silent, or whose silence could hide a membership it
/// does not list, answers <see cref="MembershipAnswer.Unknown"/> (ADR010).
/// </remarks>
internal sealed class DirectoryMembership(
    IOptions<IdentityServerConfig> options,
    UserManagementConfig userManagement,
    IHttpClientFactory httpClients,
    ILogger<DirectoryMembership> logger)
{
    internal const string GitHubClientName = "github-membership";

    /// <summary>
    /// The person's membership as <paramref name="principal"/>, the provider's own answer, shows it. Null when the
    /// platform is not directory-sourced or <paramref name="provider"/> is not the directory's.
    /// </summary>
    /// <param name="accessToken">The person's own token at the provider, which GitHub's endpoint is asked with.</param>
    public async Task<Membership?> CheckAsync(
        string provider,
        ClaimsPrincipal principal,
        string? accessToken,
        CancellationToken cancellationToken)
    {
        var directory = options.Value.Identity.Directory;

        if (!userManagement.IsDirectorySourced || !directory.Reads(provider) || directory.Groups.Count is 0)
            return null;

        // Only GitHub's names several; the others name one group, whose name may hold a comma.
        var group = directory.Group!.Trim();

        var membership = options.Value.Identity.ExternalProviders.GetValueOrDefault(provider)?.Type switch
        {
            ExternalProviderType.GitHub => await GitHubAsync(directory.Groups, accessToken, cancellationToken),
            ExternalProviderType.GitLab => GitLab(principal, group),
            ExternalProviderType.Entra => Entra(principal, group),
            ExternalProviderType.Okta => Okta(principal, group),
            _ => null
        };

        if (membership is { Answer: MembershipAnswer.Unknown, Reason: var reason })
            logger.LogWarning("A {Provider} sign-in could not say whether its person is a member: {Reason}", provider, reason);

        return membership;
    }

    // ── GitHub ──

    /// <summary>A member of any of <paramref name="organizations"/>, as GitHub answers the person themselves.</summary>
    /// <remarks>
    /// A missing membership is believed only from a token granted <c>read:org</c>: without it GitHub answers 404 for an
    /// organisation the person does belong to. A pending membership is an invitation not yet accepted, which GitHub's
    /// own pages do not let in either.
    /// </remarks>
    internal async Task<Membership> GitHubAsync(
        IReadOnlyList<string> organizations,
        string? accessToken,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(accessToken))
            return Membership.Unknown("GitHub's sign-in returned no access token to ask with.");

        string? pending = null;
        string? unknown = null;

        foreach (var organization in organizations)
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Get, $"user/memberships/orgs/{Uri.EscapeDataString(organization)}");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

            try
            {
                using var response = await httpClients.CreateClient(GitHubClientName).SendAsync(request, cancellationToken);

                if (response.StatusCode is HttpStatusCode.OK)
                {
                    using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));

                    switch (body.RootElement.TryGetProperty("state", out var state) ? state.GetString() : null)
                    {
                        case "active":
                            return Membership.Member;
                        case "pending":
                            pending ??= organization;
                            continue;
                    }
                }

                if (response.StatusCode is HttpStatusCode.NotFound && GrantsReadOrg(response))
                    continue;

                unknown ??= $"GitHub answered {(int)response.StatusCode} for the membership of {organization}"
                            + (GrantsReadOrg(response) ? "." : ", and the sign-in was not granted read:org.");
            }
            catch (Exception failure) when (failure is HttpRequestException or JsonException
                                                or TaskCanceledException { CancellationToken.IsCancellationRequested: false })
            {
                unknown ??= $"GitHub could not be asked for the membership of {organization}: {failure.Message}";
            }
        }

        if (unknown is not null)
            return Membership.Unknown(unknown);

        return pending is not null
            ? Membership.NotMember($"Your invitation to {pending} on GitHub has not been accepted yet. Accept it on "
                                   + "GitHub, then sign in again.")
            : Membership.NotMember($"GitHub says you are not a member of {string.Join(" or ", organizations)}, "
                                   + "whose members may sign in here.");
    }

    /// <summary>
    /// Whether the token was granted a scope that reads organisation membership, as GitHub reports it.
    /// </summary>
    private static bool GrantsReadOrg(HttpResponseMessage response) =>
        response.Headers.TryGetValues("X-OAuth-Scopes", out var values)
        && values.SelectMany(value => value.Split(',', StringSplitOptions.TrimEntries))
            .Any(scope => scope is "read:org" or "write:org" or "admin:org");

    // ── Claims ──

    /// <summary>A member when the token's <c>groups</c> lists the group's object id.</summary>
    /// <remarks>
    /// When a person has more groups than a token holds, Entra names where to ask instead (the overage), which is no
    /// answer.
    /// </remarks>
    internal static Membership Entra(ClaimsPrincipal principal, string group)
    {
        if (principal.HasClaim(claim => claim.Type is "hasgroups")
            || principal.FindFirstValue("_claim_names")?.Contains("\"groups\"", StringComparison.Ordinal) is true)
        {
            return Membership.Unknown("Entra had more groups for this person than a token holds.");
        }

        return Listed(principal, "groups", group, "Entra",
            "Entra sent no groups claim; the app registration has to emit security groups.");
    }

    /// <summary>
    /// A member when the token's <c>groups</c> lists the group's name, which is what Okta's claim carries.
    /// </summary>
    internal static Membership Okta(ClaimsPrincipal principal, string group) =>
        Listed(principal, "groups", group, "Okta",
            "Okta sent no groups claim; the app's groups claim filter has to include the directory's group.");

    /// <summary>A member when GitLab lists the group or an ancestor of it. GitLab's silence never refuses.</summary>
    /// <remarks>
    /// Neither claim lists a membership through a shared group, so somebody who has left is archived by the sync rather
    /// than refused here (ADR010).
    /// </remarks>
    internal static Membership GitLab(ClaimsPrincipal principal, string group)
    {
        var inherited = Values(principal, "groups");
        var direct = Values(principal, "groups_direct");

        if (inherited.Contains(group, StringComparer.OrdinalIgnoreCase)
            || direct.Any(path => string.Equals(path, group, StringComparison.OrdinalIgnoreCase)
                                  || group.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase)))
        {
            return Membership.Member;
        }

        return Membership.Unknown(inherited.Count + direct.Count is 0
            ? "GitLab sent no groups claim; the sign-in has to ask for the openid scope."
            : $"GitLab does not list {group} among this person's groups, which leaves out a group shared with it.");
    }

    private static Membership Listed(ClaimsPrincipal principal, string claim, string group, string provider, string missing)
    {
        var groups = Values(principal, claim);

        if (groups.Count is 0)
            return Membership.Unknown(missing);

        return groups.Contains(group, StringComparer.OrdinalIgnoreCase)
            ? Membership.Member
            : Membership.NotMember($"{provider} says you are not a member of the group whose members may sign in here.");
    }

    /// <summary>A claim's values, whether the client split its array into one claim each or kept it as JSON.</summary>
    internal static IReadOnlyList<string> Values(ClaimsPrincipal principal, string claim) =>
    [
        .. principal.FindAll(claim).SelectMany(found => found.Value.StartsWith('[')
            ? JsonSerializer.Deserialize<string[]>(found.Value) ?? []
            : [found.Value])
    ];
}
