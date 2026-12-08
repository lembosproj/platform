using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Hosting;
using Lembos.Platform.Worker.Workflows.DirectorySync.Infrastructure;
using StrawberryShake;
using Temporalio.Activities;
using Temporalio.Exceptions;

namespace Lembos.Platform.Worker.Workflows.DirectorySync;

/// <summary>
/// The steps of a directory sync, each one a call to a service's own API.
/// </summary>
/// <remarks>
/// Every write goes over HTTP as an authenticated service account, so it passes the same authorization as a person's
/// request. It can do only what the Provisioner role grants.
/// </remarks>
internal sealed class DirectorySyncActivities(
    IServiceProvider services,
    IHttpClientFactory httpClients,
    IOrchestratorInternalClient orchestrator,
    ILogger<DirectorySyncActivities> logger)
{
    internal const string IdentityClientName = "identity-admin";

    [Activity(DirectorySyncActivityNames.FetchRoster)]
    public async Task<IReadOnlyList<RosterMember>> FetchRosterAsync(string provider)
    {
        var source = services.GetService<IDirectorySource>();

        if (source is null)
        {
            // Non-retryable: no amount of waiting configures a directory. Retrying would bury the reason
            // under a retry count and make an unconfigured deployment look like a flaky one.
            throw new ApplicationFailureException(
                $"No directory source is configured for '{provider}'.", nonRetryable: true);
        }

        try
        {
            var members = await source.ListMembersAsync(ActivityExecutionContext.Current.CancellationToken);

            return [.. members.Select(member => new RosterMember(
                member.ExternalId,
                member.Email,
                member.DisplayName,
                member.AvatarUrl,
                member.ProfileUrl,
                member.ConferredRoles))];
        }
        catch (DirectoryRateLimitedException exception)
        {
            // The one failure that clears on its own, retried after the wait the directory states. The policy's own
            // backoff gave up after about fifteen minutes, before an hourly budget had refilled.
            logger.LogWarning(exception,
                "Rate limited by the directory; retrying after {RetryAfter}.", exception.RetryAfter);
            throw new ApplicationFailureException(
                exception.Message, errorType: DirectorySyncActivityNames.RateLimited, nextRetryDelay: exception.RetryAfter);
        }
        catch (DirectoryCredentialRefusedException refused)
        {
            // No token, or one its provider would not issue: the next attempt meets the same answer, and the hour of
            // retries a network fault deserves would only delay the credential's page saying so.
            throw new ApplicationFailureException(
                refused.Message, errorType: DirectorySyncActivityNames.CredentialRefused, nonRetryable: true);
        }
        catch (DirectoryRefusedException refused) when (refused.IsCredential)
        {
            throw new ApplicationFailureException(
                refused.Message, errorType: DirectorySyncActivityNames.CredentialRefused, nonRetryable: true);
        }
    }

    /// <summary>
    /// Tells the credential the directory is read with, and Identity, what this read found (ADR010).
    /// </summary>
    /// <remarks>
    /// Never fails the sync: a record that could not be written is worth a warning, not a failed or retried run. The
    /// two records are written independently for the same reason.
    /// </remarks>
    [Activity(DirectorySyncActivityNames.RecordRead)]
    public async Task RecordReadAsync(string provider, DirectoryRead read)
    {
        var ct = ActivityExecutionContext.Current.CancellationToken;

        try
        {
            var recorded = await orchestrator.RecordDirectoryRead.ExecuteAsync(
                new RecordDirectoryReadInput { Status = read.Status, Message = read.Message, RosterSize = read.RosterSize },
                ct);

            if (recorded.Refusals(data => data.RecordDirectoryRead) is { Count: > 0 } errors)
                logger.LogWarning("The Orchestrator refused the directory's read record: {Error}", errors[0].Message);
            else if (recorded.Data?.RecordDirectoryRead.Id is null)
                logger.LogWarning("No credential reads the directory, so this read was recorded nowhere.");
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            logger.LogWarning(failure, "The directory's read could not be recorded on its credential.");
        }

        try
        {
            using var response = await httpClients.CreateClient(IdentityClientName).PutAsJsonAsync(
                "admin/accounts/directory",
                new { Provider = provider, Healthy = read.Status == "Reachable", read.Message },
                ct);

            if (!response.IsSuccessStatusCode)
                logger.LogWarning("Identity refused the directory's status: {Status}.", (int)response.StatusCode);
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            logger.LogWarning(failure, "Identity could not be told how the directory read went.");
        }
    }

    [Activity(DirectorySyncActivityNames.ListProvisioned)]
    public async Task<IReadOnlyList<ProvisionedAccount>> ListProvisionedAsync(string provider)
    {
        var client = httpClients.CreateClient(IdentityClientName);

        var accounts = await client.GetFromJsonAsync<List<ProvisionedAccount>>(
            $"admin/accounts?provider={Uri.EscapeDataString(provider)}",
            ActivityExecutionContext.Current.CancellationToken);

        return accounts ?? [];
    }

    /// <summary>
    /// Creates the account and the principal, in that order.
    /// </summary>
    /// <remarks>
    /// Identity first, because it mints the id the Orchestrator adopts (ADR007). Both calls are idempotent: Identity
    /// matches an existing external login, and the Orchestrator matches an existing principal by id. So a redelivery
    /// after a partial success completes the half that is missing.
    /// </remarks>
    [Activity(DirectorySyncActivityNames.ProvisionMember)]
    public async Task<Guid> ProvisionMemberAsync(string provider, RosterMember member)
    {
        var cancellationToken = ActivityExecutionContext.Current.CancellationToken;
        var client = httpClients.CreateClient(IdentityClientName);

        var response = await client.PostAsJsonAsync("admin/accounts", new
        {
            Provider = provider,
            member.ExternalId,
            member.Email,
            member.DisplayName
        }, cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);

            // A refusal is permanent; a fault is not. Retrying a 403 forever would hide a missing permission
            // behind a retry count, which is the failure mode this whole design is trying to avoid.
            if ((int)response.StatusCode is >= 400 and < 500)
            {
                throw new ApplicationFailureException(
                    $"Identity refused to provision {member.DisplayName}: {response.StatusCode} {body}",
                    nonRetryable: true);
            }

            throw new InvalidOperationException(
                $"Identity could not provision {member.DisplayName}: {response.StatusCode} {body}");
        }

        var account = await response.Content.ReadFromJsonAsync<ProvisionAccountResult>(cancellationToken)
            ?? throw new InvalidOperationException("Identity returned no account.");

        var registered = await orchestrator.RegisterUser.ExecuteAsync(
            new RegisterUserInput
            {
                Id = account.Id,
                Name = member.DisplayName,
                Email = member.Email,
                AvatarUrl = member.AvatarUrl,
                ProfileUrl = member.ProfileUrl,
                Roles = member.Roles is null ? null : [.. member.Roles]
            },
            cancellationToken);

        registered.EnsureNoErrors(data => data.RegisterUser);

        logger.LogInformation("Provisioned {DisplayName} as {AccountId} (created: {Created}).",
            member.DisplayName, account.Id, account.Created);

        return account.Id;
    }

    /// <summary>
    /// Brings people the platform already knows back into agreement with the directory.
    /// </summary>
    /// <remarks>
    /// Everybody, every run, not only joiners. Names, addresses and roles are the directory's, and they change while
    /// the person stays. Every write behind it is idempotent, so a retry that redoes its chunk costs nothing.
    /// </remarks>
    [Activity(DirectorySyncActivityNames.ReconcileMembers)]
    public async Task<int> ReconcileMembersAsync(string provider, IReadOnlyList<RosterMember> members)
    {
        var reconciled = 0;

        foreach (var member in members)
        {
            // The same call joiners take. It is an upsert on both sides — Identity matches the external
            // login, the Orchestrator matches the id — so this is the provisioning path run against people it
            // has already provisioned, which is what makes it safe to repeat.
            await ProvisionMemberAsync(provider, member);
            reconciled++;
        }

        return reconciled;
    }

    /// <summary>
    /// Archives someone the directory no longer lists, on both sides. Nothing is deleted (ADR010).
    /// </summary>
    /// <remarks>
    /// The Orchestrator first, then Identity at the concurrency token the departure left. A sync that started before
    /// the departure read this person as still here, and Identity refuses its restore at that token (ADR007).
    /// </remarks>
    [Activity(DirectorySyncActivityNames.ArchiveMember)]
    public async Task ArchiveMemberAsync(Guid accountId)
    {
        var cancellationToken = ActivityExecutionContext.Current.CancellationToken;

        var departed = await orchestrator.RecordDirectoryDeparture.ExecuteAsync(accountId, cancellationToken);
        departed.EnsureNoErrors(data => data.RecordDirectoryDeparture);

        // Read back rather than taken from the departure, which answers with an id: the token is the record's, and so
        // is the status — somebody restored since is the restorer's to carry to Identity, at a token past this one.
        var read = await orchestrator.GetUserForSync.ExecuteAsync(accountId, cancellationToken);
        read.EnsureNoErrors();

        if (read.Data?.User is not { Status: PrincipalStatus.Archived } user)
        {
            logger.LogInformation("{AccountId} is no longer archived; leaving their account to the sync that restored them.", accountId);
            return;
        }

        var client = httpClients.CreateClient(IdentityClientName);
        var response = await client.PostAsync(
            $"admin/accounts/{accountId}/archive?concurrencyToken={user.Audit.ConcurrencyToken}", null, cancellationToken);

        if (response is { IsSuccessStatusCode: false, StatusCode: not System.Net.HttpStatusCode.NotFound })
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            throw new InvalidOperationException(
                $"Identity could not archive {accountId}: {response.StatusCode} {body}");
        }

        logger.LogInformation("Archived {AccountId}; the directory no longer lists them.", accountId);
    }

    private sealed record ProvisionAccountResult(Guid Id, bool Created);
}
