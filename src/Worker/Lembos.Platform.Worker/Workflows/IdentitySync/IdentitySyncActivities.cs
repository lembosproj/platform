using Lembos.Core.Authorization;
using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Hosting;
using StrawberryShake;
using Temporalio.Activities;
using Temporalio.Exceptions;

namespace Lembos.Platform.Worker.Workflows.IdentitySync;

/// <summary>
/// The steps of an Identity sync: read the Orchestrator's record, write it onto the account.
/// </summary>
/// <remarks>
/// Every call goes over HTTP as a service account, so this can do only what the Provisioner role grants. Each write
/// sends the whole value, not a difference, so a redelivered activity writes the same values again.
/// </remarks>
internal sealed class IdentitySyncActivities(
    IHttpClientFactory httpClients,
    IOrchestratorInternalClient orchestrator,
    ILogger<IdentitySyncActivities> logger)
{
    internal const string IdentityClientName = "identity-admin";

    // ── Reads ──

    [Activity(IdentitySyncActivityNames.ReadUser)]
    public async Task<SyncedUser> ReadUserAsync(Guid userId)
    {
        var result = await orchestrator.GetUserForSync.ExecuteAsync(
            userId, ActivityExecutionContext.Current.CancellationToken);

        result.EnsureNoErrors();

        var user = result.Data?.User;

        if (user is null)
        {
            logger.LogInformation("{UserId} no longer exists; nothing to synchronize.", userId);
            return SyncedUser.Missing(userId);
        }

        return new SyncedUser(
            Found: true,
            user.Id,
            user.Name,
            user.Email,
            user.Status.ToString(),
            [.. user.Roles
                // An archived role grants nothing, so carrying it would restore authority the Orchestrator
                // has withdrawn. Filtered here rather than in Identity, because "archived" is a concept only
                // this side has.
                .Where(role => role.Status != RoleStatus.Archived)
                .Select(role => new SyncedRole(role.Id, role.Name, [.. role.Permissions]))],
            user.Audit.ConcurrencyToken,
            user.AwaitsIdentitySync);
    }

    /// <summary>One role as the Orchestrator defines it, or null when it no longer exists.</summary>
    [Activity(IdentitySyncActivityNames.ReadRole)]
    public async Task<SyncedRole?> ReadRoleAsync(Guid roleId)
    {
        var result = await orchestrator.GetRoleForSync.ExecuteAsync(
            roleId, ActivityExecutionContext.Current.CancellationToken);

        result.EnsureNoErrors();

        var role = result.Data?.Role;

        if (role is null)
            return null;

        // An archived role keeps its definition here and grants nothing there. Pushing it with an empty set
        // is what withdraws the authority, and it is reversible — restoring the role syncs the list back.
        var archived = role.Status == RoleStatus.Archived;

        return new SyncedRole(
            role.Id, role.Name, archived ? [] : [.. role.Permissions], role.Audit.ConcurrencyToken, role.AwaitsIdentitySync);
    }

    // ── Writes ──

    /// <summary>Creates the sign-in account an invitation implies, under the Orchestrator's own id.</summary>
    [Activity(IdentitySyncActivityNames.ProvisionAccount)]
    public async Task<bool> ProvisionAccountAsync(SyncedUser user)
    {
        var response = await Identity().PostAsJsonAsync(
            "admin/accounts/invited",
            new { Id = user.Id, DisplayName = user.Name, user.Email },
            ActivityExecutionContext.Current.CancellationToken);

        await EnsureAcceptedAsync(response, $"provision an account for {user.Id}");

        var created = await response.Content.ReadFromJsonAsync<ProvisionAccountResponse>(
            ActivityExecutionContext.Current.CancellationToken);

        return created?.Created ?? false;
    }

    /// <remarks>
    /// It cannot be undone, so the workflow re-reads the person's status just before it calls this (ADR007). Identity
    /// also gives no second link to a person who has already accepted.
    /// </remarks>
    [Activity(IdentitySyncActivityNames.SendInvitation)]
    public async Task SendInvitationAsync(Guid userId)
    {
        var response = await Identity().PostAsync(
            $"admin/accounts/{userId}/invitation",
            content: null,
            ActivityExecutionContext.Current.CancellationToken);

        await EnsureAcceptedAsync(response, $"invite {userId}");
    }

    /// <summary>
    /// Adds the person's concurrency token to the route, so Identity can refuse a push that a newer one overtook
    /// (ADR007).
    /// </summary>
    private static string AtConcurrencyToken(string route, SyncedUser user) =>
        user.ConcurrencyToken is { } token ? $"{route}?concurrencyToken={token}" : route;

    /// <summary>Writes the platform's name and address onto the account.</summary>
    [Activity(IdentitySyncActivityNames.PushProfile)]
    public async Task PushProfileAsync(SyncedUser user)
    {
        var response = await Identity().PutAsJsonAsync(
            AtConcurrencyToken($"admin/accounts/{user.Id}/profile", user),
            new { DisplayName = user.Name, user.Email },
            ActivityExecutionContext.Current.CancellationToken);

        // A directory-owned account refuses this, and that refusal is correct rather than a failure: in that
        // mode the directory owns both fields and its own sync carries them. Absorbed so one person's
        // ownership does not fail a run that has other things to do.
        if (response.StatusCode is System.Net.HttpStatusCode.Conflict)
        {
            logger.LogInformation("{UserId}'s profile is owned elsewhere; leaving it alone.", user.Id);
            return;
        }

        // No account yet, exactly as PushStatus absorbs it. A person's provisioning and their first sync are
        // two triggers written by one commit — an invitation that also joins a group writes both — and the
        // dispatcher starts workflows rather than awaiting them, so the sync can reach here while
        // provisioning is still a request or two from having created the account. Failing would be
        // permanent: a 4xx is raised non-retryable below.
        //
        // Nothing is lost by returning. Provisioning creates the account with this same name and address, so
        // the push this skips is a re-assertion of what the account is about to be given.
        if (response.StatusCode is System.Net.HttpStatusCode.NotFound)
        {
            logger.LogInformation("{UserId} has no account to carry a profile to yet.", user.Id);
            return;
        }

        await EnsureAcceptedAsync(response, $"push {user.Id}'s profile");
    }

    /// <summary>Makes the account hold exactly the roles the Orchestrator says it holds.</summary>
    [Activity(IdentitySyncActivityNames.PushRoles)]
    public async Task PushRolesAsync(SyncedUser user)
    {
        var response = await Identity().PutAsJsonAsync(
            AtConcurrencyToken($"admin/accounts/{user.Id}/roles", user),
            new
            {
                Roles = user.Roles.Select(role => new
                {
                    role.Id,
                    role.Name,
                    role.Permissions,
                    IsAdmin = IsAdministrator(role.Id)
                })
            },
            ActivityExecutionContext.Current.CancellationToken);

        // Absorbed for the reason the profile push absorbs it — the account may not exist yet — and safe for
        // the same reason: provisioning pushes these roles itself once it has created the account.
        if (response.StatusCode is System.Net.HttpStatusCode.NotFound)
        {
            logger.LogInformation("{UserId} has no account to carry roles to yet.", user.Id);
            return;
        }

        await EnsureAcceptedAsync(response, $"push {user.Id}'s roles");

        // The last push, so Identity now holds the person's status and roles as read. Confirmed here rather than as
        // a step of its own, as a service account's credential is: only an accepted push may say so, and a 404
        // absorbed above is not one. A redelivery pushes the same roles and confirms again, which finds nothing owed.
        if (user is { AwaitsIdentitySync: true, ConcurrencyToken: { } concurrencyToken })
        {
            var confirmed = await orchestrator.ConfirmUserAccessSynced.ExecuteAsync(
                user.Id, concurrencyToken, ActivityExecutionContext.Current.CancellationToken);

            confirmed.EnsureNoErrors(data => data.ConfirmUserAccessSynced);
        }
    }

    /// <summary>Locks or unlocks the account to match the platform's record of the person.</summary>
    [Activity(IdentitySyncActivityNames.PushStatus)]
    public async Task PushStatusAsync(SyncedUser user)
    {
        // Archived is the only status that closes an account. Invited and Active both leave it usable — one
        // has not been accepted yet, which Identity already knows — so anything else restores.
        var archived = string.Equals(user.Status, "Archived", StringComparison.OrdinalIgnoreCase);
        var route = archived ? "archive" : "restore";

        var response = await Identity().PostAsync(
            AtConcurrencyToken($"admin/accounts/{user.Id}/{route}", user),
            content: null,
            ActivityExecutionContext.Current.CancellationToken);

        // Nothing to close or open — an invitation that was never provisioned, most often. The next sync for
        // this person will find the account once it exists.
        if (response.StatusCode is System.Net.HttpStatusCode.NotFound)
        {
            logger.LogInformation("{UserId} has no account to {Route}.", user.Id, route);
            return;
        }

        await EnsureAcceptedAsync(response, $"{route} {user.Id}");
    }

    [Activity(IdentitySyncActivityNames.PushRole)]
    public async Task PushRoleAsync(SyncedRole role)
    {
        var response = await Identity().PutAsJsonAsync(
            $"admin/accounts/roles/{role.Id}",
            new { role.Id, role.Name, role.Permissions, IsAdmin = IsAdministrator(role.Id) },
            ActivityExecutionContext.Current.CancellationToken);

        await EnsureAcceptedAsync(response, $"push role {role.Name}");

        if (role is { AwaitsIdentitySync: true, ConcurrencyToken: { } concurrencyToken })
        {
            var confirmed = await orchestrator.ConfirmRoleAccessSynced.ExecuteAsync(
                role.Id, concurrencyToken, ActivityExecutionContext.Current.CancellationToken);

            confirmed.EnsureNoErrors(data => data.ConfirmRoleAccessSynced);
        }
    }

    [Activity(IdentitySyncActivityNames.ActivateUser)]
    public async Task<bool> ActivateUserAsync(Guid userId)
    {
        var result = await orchestrator.RecordFirstSignIn.ExecuteAsync(
            userId, ActivityExecutionContext.Current.CancellationToken);

        // Already Active is the expected answer to a redelivery, and the command is written to absorb it —
        // see the idempotence rule in ADR008. A genuine refusal still surfaces here.
        result.EnsureNoErrors(data => data.RecordFirstSignIn);

        return true;
    }

    // ── A team's machine ──

    /// <summary>
    /// Reads a machine as the Orchestrator holds it, writes it onto Identity, and confirms the key set.
    /// </summary>
    [Activity(IdentitySyncActivityNames.SyncServiceAccount)]
    public async Task<ServiceAccountSyncResult> SyncServiceAccountAsync(Guid serviceAccountId)
    {
        var cancellation = ActivityExecutionContext.Current.CancellationToken;

        var read = await orchestrator.GetServiceAccountForSync.ExecuteAsync(serviceAccountId, cancellation);
        read.EnsureNoErrors();

        var account = read.Data?.ServiceAccountForSync;

        // Gone, or one the platform declares — which Identity reconciles from its own configuration.
        if (account is null)
        {
            logger.LogInformation("{ServiceAccountId} is not a machine this sync carries; nothing to do.", serviceAccountId);
            return new ServiceAccountSyncResult(Skipped: true, Status: "missing", Roles: 0, CredentialCarried: false);
        }

        // An archived role grants nothing, for the reason ReadUserAsync leaves it out.
        var roles = account.Roles
            .Where(role => role.Status != RoleStatus.Archived)
            .Select(role => new { role.Id, role.Name, role.Permissions, IsAdmin = IsAdministrator(role.Id) })
            .ToList();

        var response = await Identity().PutAsJsonAsync(
            $"admin/accounts/service/{account.Id}",
            new
            {
                account.ClientId,
                DisplayName = account.Name,
                Status = account.Status.ToString(),
                account.RequiresDelegation,
                Roles = roles,
                Keys = account.Keys.Select(key => new { key.KeyId, key.PublicKey })
            },
            cancellation);

        await EnsureAcceptedAsync(response, $"synchronize service account {account.Id}");

        // Nothing owed: the credential Identity holds is the one on record, and this run carried roles or a
        // status. Confirming anyway would be harmless — the command is idempotent — but says something false.
        if (!account.AwaitsProvisioning || account.CredentialIssuedAt is not { } issuedAt)
            return new ServiceAccountSyncResult(Skipped: false, account.Status.ToString(), roles.Count, CredentialCarried: false);

        var confirmed = await orchestrator.ConfirmServiceAccountProvisioned.ExecuteAsync(
            new ConfirmServiceAccountProvisionedInput { Id = account.Id, CredentialIssuedAt = issuedAt },
            cancellation);

        confirmed.EnsureNoErrors(data => data.ConfirmServiceAccountProvisioned);

        return new ServiceAccountSyncResult(Skipped: false, account.Status.ToString(), roles.Count, CredentialCarried: true);
    }

    private HttpClient Identity() => httpClients.CreateClient(IdentityClientName);

    private static bool IsAdministrator(Guid roleId) => roleId == BuiltInRoles.AdministratorId;

    /// <summary>
    /// Throws a non-retryable failure for a 4xx refusal, and a retryable one for any other failed response.
    /// </summary>
    /// <remarks>
    /// The refusals here are all decisions: a directory owns the account, an address is taken, the account is a
    /// machine. Retrying one until the attempts run out hides the reason under a retry count.
    /// </remarks>
    private static async Task EnsureAcceptedAsync(HttpResponseMessage response, string what)
    {
        if (response.IsSuccessStatusCode)
            return;

        var body = await response.Content.ReadAsStringAsync(
            ActivityExecutionContext.Current.CancellationToken);

        if ((int)response.StatusCode is >= 400 and < 500)
        {
            throw new ApplicationFailureException(
                $"Identity refused to {what}: {response.StatusCode} {body}", nonRetryable: true);
        }

        throw new InvalidOperationException($"Identity could not {what}: {response.StatusCode} {body}");
    }

    private sealed record ProvisionAccountResponse(Guid Id, bool Created);
}
