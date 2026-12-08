using Lembos.Core;
using Lembos.Core.Authorization;
using Lembos.Identity.Client;
using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Hosting;
using Lembos.Platform.Worker.Hosting.Authentication;
using Lembos.Platform.Worker.Tools.Execution;
using Lembos.Platform.Worker.Tools.Execution.Artifacts;
using Lembos.Platform.Worker.Tools.Execution.Sessions;
using Lembos.Platform.Worker.Workflows.Checks.Infrastructure;
using Lembos.Platform.Worker.Workflows.DirectorySync.Infrastructure;
using StrawberryShake;
using Temporalio.Activities;
using BlueprintVersionAvailability = Lembos.Core.Infrastructure.BlueprintVersionAvailability;
using VerificationStatus = Lembos.Core.Infrastructure.VerificationStatus;

namespace Lembos.Platform.Worker.Workflows.Checks;

/// <summary>Does one step of a check from a tool's fleet and records what it found, which completes the step.</summary>
/// <remarks>
/// Served on each tool fleet's check queue (<see cref="CheckWorker"/>, ADR018). Runs as the Execution Agent, which may
/// obtain a session or a check's material, move a check's steps and record the answer, and nothing that would let it
/// change the subject it checked.
/// <para>
/// <b>A failed check is a result.</b> Everything the subject can answer is recorded. Only a failure to reach the
/// Orchestrator escapes, for the activity's retry.
/// </para>
/// </remarks>
internal sealed class ConnectionCheckActivities(
    IOrchestratorInternalClient orchestrator,
    ArtifactProbe artifacts,
    SourceAccessProbe sourceAccess,
    IdentityProbe identity,
    IHttpClientFactory clients,
    IServiceProvider services,
    ILogger<ConnectionCheckActivities> logger)
{
    private const string Reason = "connection check";

    private const string SourceAccessPurpose = "SourceAccess";

    // ── Execution targets ──

    [Activity(ConnectionCheckActivityNames.ProbeTarget)]
    public async Task<CheckStepOutcome> ProbeTargetAsync(WorkflowStep step, Guid targetId)
    {
        var ct = ActivityExecutionContext.Current.CancellationToken;

        if (await orchestrator.EndedAsync(step, ct) is { } ended)
            return ended;

        var read = await orchestrator.GetExecutionTargetForToolWork.ExecuteAsync(targetId, ct);
        read.EnsureNoErrors();

        if (read.Data?.ExecutionTarget is not { } target)
            return await GoneAsync(step, ConnectionCheckReasons.TargetGone, ct);

        if (target.Status == ExecutionTargetStatus.Decommissioned)
            return await GoneAsync(step, ConnectionCheckReasons.TargetDecommissioned, ct);

        await orchestrator.StartStepAsync(step, ct);

        var result = await ProbeAsync(target, step, ct);

        logger.LogInformation(
            "Checked {Target}: {Status}. {Message}", target.QualifiedName, result.Status, result.Message);

        var recorded = await orchestrator.RecordExecutionTargetVerification.ExecuteAsync(
            new RecordExecutionTargetVerificationInput
            {
                Id = targetId,
                Status = result.Status.ToString(),
                Message = result.Message,
                Step = step.Ref()
            },
            ct);

        recorded.EnsureNoErrors(data => data.RecordExecutionTargetVerification);

        return CheckStepOutcome.Done;
    }

    private async Task<ProbeResult> ProbeAsync(
        IGetExecutionTargetForToolWork_ExecutionTarget target,
        WorkflowStep step,
        CancellationToken ct)
    {
        // The session a tool step would be given — the broker is part of what is being checked: an assumed role that
        // no longer trusts the platform fails here, not at STS from the worker. Issued for this step, while its attempt
        // runs, and for nothing else.
        var session = await orchestrator.IssueExecutionTargetSession.ExecuteAsync(
            new IssueExecutionTargetSessionInput
            {
                Id = target.Id,
                LifetimeMinutes = 15,
                Reason = Reason,
                Step = step.Ref()
            },
            ct);

        if (session.Refusals(data => data.IssueExecutionTargetSession).Count > 0 || session.Data?.IssueExecutionTargetSession.ExecutionTargetSession is not { } issued)
        {
            var message = string.Join(" ", session.Errors.Select(error => error.Message));

            return new ProbeResult(
                message.Contains("denied", StringComparison.OrdinalIgnoreCase)
                || message.Contains("not authorized", StringComparison.OrdinalIgnoreCase)
                    ? VerificationStatus.Unauthorized
                    : VerificationStatus.Misconfigured,
                $"The platform could not open a session for this target: {message}");
        }

        // Asked by what was issued, which says what the target is reached with: an AWS session of STS, a Cloudflare token
        // of the account, a cluster's of the cluster.
        return IssuedSession.From(issued) switch
        {
            AwsSession aws => await AwsTargetProbe.ProbeAsync(aws, (target as IAccountConnectionFields)?.AccountId, ct),
            CloudflareSession cloudflare when target is ICloudflareConnectionFields account => await CloudflareApi.CheckAccountAsync(
                clients.CreateClient(SourceAccessProbe.HttpClientName), account.CloudflareAccountId, cloudflare.Token, ct),
            AzureAmbientSession or AzureServicePrincipalSession when target is IAzureConnectionFields azure =>
                await CheckSubscriptionAsync(IssuedSession.From(issued), target.EmulatorUrl, azure, ct),
            GcpTokenSession or GcpAmbientSession => await CheckProjectAsync(IssuedSession.From(issued), target as IGcpConnectionFields, ct),
            ClusterSession cluster => await KubernetesTargetProbe.ProbeAsync(cluster, ct),
            var other => new ProbeResult(
                VerificationStatus.Misconfigured, $"Connections reached with {Article.Before(other.GetType().Name)} cannot be checked yet.")
        };
    }

    private async Task<ProbeResult> CheckSubscriptionAsync(
        IssuedSession session,
        string? emulatorUrl,
        IAzureConnectionFields azure,
        CancellationToken ct)
    {
        var (credential, who) = AzureSignIn.For(session);
        var cloud = Enum.Parse<Lembos.Core.Infrastructure.AzureCloud>(azure.Cloud.ToString());
        var client = clients.CreateClient(SourceAccessProbe.HttpClientName);
        var subscription = await AzureSubscriptionProbe.CheckAsync(
            client, credential, who, emulatorUrl ?? Core.Infrastructure.AzureClouds.ResourceManagerUrl(cloud),
            azure.SubscriptionId, ct);

        if (subscription.Status != VerificationStatus.Reachable || azure.StateStorage is not { } storage)
            return subscription;

        var store = AzureStateStore.Of(
            azure.SubscriptionId, storage.Location, storage.ResourceGroup, storage.StorageAccount, storage.Container);

        return await AzureStateStorageProbe.CheckAsync(
            AzureStateStorageApi.For(client, credential, store, cloud, emulatorUrl), subscription, ct);
    }

    private async Task<ProbeResult> CheckProjectAsync(IssuedSession session, IGcpConnectionFields? connection, CancellationToken ct)
    {
        var project = session switch
        {
            GcpTokenSession token => token.Project,
            GcpAmbientSession { Project: { } place } => place,
            _ => null
        };

        if (project is null)
            return new ProbeResult(VerificationStatus.Misconfigured, "The session names no project to check.");

        try
        {
            var (token, who) = await GcpSignIn.ForAsync(session, ct);
            var client = clients.CreateClient(SourceAccessProbe.HttpClientName);
            var read = await GcpProjectProbe.CheckAsync(client, token, who, project, ct);

            if (read.Status != VerificationStatus.Reachable || connection?.GcsStateBucket is not { } bucket)
                return read;

            var store = GcsStateBucket.Of(project.ProjectId, bucket.Location, bucket.BucketName, project.UniverseDomain, project.EmulatorUrl);

            return await GcsStateBucketProbe.CheckAsync(new GcsStateBucketApi(client, token, store), who, read, ct);
        }
        catch (GcpSignInRefused refused)
        {
            return new ProbeResult(refused.Status, refused.Message);
        }
    }

    // ── Blueprint versions ──
    //
    // One activity per step, each on the fleet of the level it touches; CheckConnectionWorkflow sequences them.

    /// <summary>
    /// Fetches a draft's proposed source the way a tool step would, and records what was found against the coordinate
    /// that was checked. An answer about a source the author has since replaced is then dropped (ADR018).
    /// </summary>
    [Activity(ConnectionCheckActivityNames.FetchProposed)]
    public async Task<CheckStepOutcome> FetchProposedAsync(WorkflowStep step, Guid blueprintId, ArtifactCoordinate proposed)
    {
        var ct = ActivityExecutionContext.Current.CancellationToken;

        if (await orchestrator.EndedAsync(step, ct) is { } ended)
            return ended;

        await orchestrator.StartStepAsync(step, ct);

        var versionId = proposed.BlueprintVersionId!.Value;
        var result = await artifacts.ProbeAsync(proposed, Reason, ct);

        logger.LogInformation(
            "Checked the source proposed for {Version}: {Status}. {Message}", versionId, result.Status, result.Message);

        var recorded = await orchestrator.RecordBlueprintDraftSourceCheck.ExecuteAsync(
            new RecordBlueprintDraftSourceCheckInput
            {
                Id = blueprintId,
                VersionId = versionId,
                Source = BlueprintTools.Input(proposed),
                Status = result.Status.ToString(),
                Message = result.Message,
                ResolvedDigest = result.ResolvedDigest,
                Step = step.Ref()
            },
            ct);

        recorded.EnsureNoErrors(data => data.RecordBlueprintDraftSourceCheck);

        return new CheckStepOutcome(Found: result);
    }

    /// <summary>
    /// Fetches the artifact of the version's own tool, or of its slot tool. The step stays running until
    /// <see cref="RecordFetchesAsync"/> records the fetches as one answer, which completes them.
    /// </summary>
    [Activity(ConnectionCheckActivityNames.Fetch)]
    public async Task<CheckStepOutcome> FetchAsync(WorkflowStep step, Guid versionId, bool slot)
    {
        var ct = ActivityExecutionContext.Current.CancellationToken;

        if (await orchestrator.EndedAsync(step, ct) is { } ended)
            return ended;

        if (await orchestrator.ReadVersionAsync(versionId, ct) is not var (_, version))
            return await GoneAsync(step, ConnectionCheckReasons.VersionGone, ct);

        if (BlueprintTools.SourceAt(version, slot) is not { } source)
        {
            return await PassAsync(
                step, slot ? ConnectionCheckReasons.NoSlotArtifact : ConnectionCheckReasons.NoOwnArtifact, ct);
        }

        await orchestrator.StartStepAsync(step, ct);

        return new CheckStepOutcome(Found: await artifacts.ProbeAsync(source, Reason, ct));
    }

    /// <summary>
    /// Records the version's one answer, runnable only if each level can be fetched, and each fetch's own answer on its
    /// step (ADR018).
    /// </summary>
    /// <remarks>The digest recorded is the version's own, because that is what its pin is compared against.</remarks>
    [Activity(ConnectionCheckActivityNames.RecordFetches)]
    public async Task<FetchesRecorded> RecordFetchesAsync(
        Guid versionId,
        WorkflowStep fetch,
        ArtifactProbeResult own,
        WorkflowStep? fetchSlot,
        ArtifactProbeResult? slot)
    {
        var ct = ActivityExecutionContext.Current.CancellationToken;

        if (await orchestrator.ReadVersionAsync(versionId, ct) is not var (blueprint, version))
        {
            List<WorkflowStep> fetches = fetchSlot is null ? [fetch] : [fetch, fetchSlot];

            foreach (var step in fetches)
                await PassAsync(step, ConnectionCheckReasons.VersionGone, ct);

            return new FetchesRecorded(ConnectionCheckReasons.VersionGone);
        }

        var result = slot is null || slot.Status == BlueprintVersionAvailability.Available
            ? own
            : slot with { Message = $"Slot level: {slot.Message}", ResolvedDigest = own.ResolvedDigest };

        logger.LogInformation(
            "Checked {Blueprint}@{Version}: {Status}. {Message}",
            blueprint.Name, version.VersionTag, result.Status, result.Message);

        List<FetchedArtifactInput> fetched = [Fetched(fetch, own)];

        if (fetchSlot is not null && slot is not null)
            fetched.Add(Fetched(fetchSlot, slot));

        var recorded = await orchestrator.RecordBlueprintVersionAvailability.ExecuteAsync(
            new RecordBlueprintVersionAvailabilityInput
            {
                Id = blueprint.Id,
                VersionId = versionId,
                Status = result.Status.ToString(),
                Message = result.Message,
                ResolvedDigest = result.ResolvedDigest,
                Fetched = fetched
            },
            ct);

        recorded.EnsureNoErrors(data => data.RecordBlueprintVersionAvailability);

        return new FetchesRecorded(Gone: null);
    }

    private static FetchedArtifactInput Fetched(WorkflowStep step, ArtifactProbeResult found) => new()
    {
        Step = step.Ref(),
        Status = found.Status.ToString(),
        Message = found.Message,
        Digest = found.ResolvedDigest
    };

    // ── Credentials ──

    /// <summary>Asks the credential's issuer whether it still accepts it, and who it says the credential is.</summary>
    [Activity(ConnectionCheckActivityNames.VerifyIdentity)]
    public async Task<CheckStepOutcome> VerifyIdentityAsync(WorkflowStep step, Guid id)
    {
        var ct = ActivityExecutionContext.Current.CancellationToken;

        if (await orchestrator.EndedAsync(step, ct) is { } ended)
            return ended;

        await orchestrator.StartStepAsync(step, ct);

        var asked = await orchestrator.IssueCredentialForIdentityCheck.ExecuteAsync(
            new IssueCredentialForIdentityCheckInput { Id = id, Reason = Reason }, ct);
        asked.EnsureNoErrors(data => data.IssueCredentialForIdentityCheck);

        if (asked.Data?.IssueCredentialForIdentityCheck.CredentialIdentityProbe is not { } probe)
            return await GoneAsync(step, ConnectionCheckReasons.CredentialGone, ct);

        var own = await identity.ProbeAsync(probe, ct);

        logger.LogInformation(
            "Checked credential {Credential} at {Issuer}: {Status}. {Message}",
            probe.CredentialName, probe.Issuer, own.Status, own.Message);

        var recorded = await orchestrator.RecordCredentialIdentityCheck.ExecuteAsync(
            new RecordCredentialIdentityCheckInput
            {
                Id = id,
                Status = own.Status.ToString(),
                Message = own.Message,
                AuthenticatedAs = own.AuthenticatedAs,
                ExpiresAt = own.ExpiresAt,
                Step = step.Ref()
            },
            ct);

        recorded.EnsureNoErrors(data => data.RecordCredentialIdentityCheck);

        return CheckStepOutcome.Done;
    }

    /// <summary>Presents the credential at each type of source it opens, one step per type.</summary>
    /// <remarks>
    /// One activity for all of them, because the material for every use is issued, and audited, in one call. A use
    /// removed since the check was made has its step marked inactive. A use added since is left to the next check.
    /// </remarks>
    [Activity(ConnectionCheckActivityNames.ProbeSourceAccess)]
    public async Task<CheckStepOutcome> ProbeSourceAccessAsync(IReadOnlyList<WorkflowStep> steps, Guid id)
    {
        var ct = ActivityExecutionContext.Current.CancellationToken;

        var found = await orchestrator.FindStepsAsync(steps, ct);
        List<WorkflowStep> open = [.. steps.Where(step => found[step] is { } state && !state.IsEnded())];

        if (open.Count == 0)
            return CheckStepOutcome.Done;

        var issued = await orchestrator.IssueCredentialForCheck.ExecuteAsync(
            new IssueCredentialForCheckInput { Id = id, Purpose = SourceAccessPurpose, Reason = Reason }, ct);
        issued.EnsureNoErrors(data => data.IssueCredentialForCheck);

        if (issued.Data?.IssueCredentialForCheck.CredentialCheckRequests is not { } checks)
        {
            foreach (var step in open)
                await PassAsync(step, ConnectionCheckReasons.CredentialGone, ct);

            return new CheckStepOutcome(Inactive: ConnectionCheckReasons.CredentialGone, Gone: true);
        }

        foreach (var step in open)
        {
            var sourceType = CheckKeys.SourceTypeOf(step.GroupKey)!;

            if (checks.FirstOrDefault(check => SourceTypeOf(check) == sourceType) is not { } check)
            {
                await PassAsync(step, ConnectionCheckReasons.NoLongerUsedFor(sourceType), ct);
                continue;
            }

            await orchestrator.StartStepAsync(step, ct);

            var result = await ProbeSourceAccessAsync(check, ct);

            logger.LogInformation(
                "Checked credential at {Address}: {Status}. {Message}", check.Address, result.Status, result.Message);

            var recorded = await orchestrator.RecordCredentialVerification.ExecuteAsync(
                new RecordCredentialVerificationInput
                {
                    Id = id,
                    Purpose = check.Purpose,
                    SourceType = sourceType,
                    Status = result.Status.ToString(),
                    Message = result.Message,
                    Step = step.Ref()
                },
                ct);

            recorded.EnsureNoErrors(data => data.RecordCredentialVerification);
        }

        return CheckStepOutcome.Done;
    }

    /// <summary>Reads the directory with the credential, where it is the one the directory is read with.</summary>
    [Activity(ConnectionCheckActivityNames.ReadDirectory)]
    public async Task<CheckStepOutcome> ReadDirectoryAsync(WorkflowStep step, Guid id)
    {
        var ct = ActivityExecutionContext.Current.CancellationToken;

        if (await orchestrator.EndedAsync(step, ct) is { } ended)
            return ended;

        var asked = await orchestrator.IssueCredentialForCheck.ExecuteAsync(
            new IssueCredentialForCheckInput { Id = id, Purpose = "Directory", Reason = Reason }, ct);
        asked.EnsureNoErrors(data => data.IssueCredentialForCheck);

        if (asked.Data?.IssueCredentialForCheck.CredentialCheckRequests is not { } reads)
            return await GoneAsync(step, ConnectionCheckReasons.CredentialGone, ct);

        if (reads.Count == 0)
            return await PassAsync(step, ConnectionCheckReasons.NoLongerReadsDirectory, ct);

        await orchestrator.StartStepAsync(step, ct);

        var (result, rosterSize) = await ProbeDirectoryAsync(services, ct);

        logger.LogInformation("Checked the directory's credential: {Status}. {Message}", result.Status, result.Message);

        var recorded = await orchestrator.RecordDirectoryRead.ExecuteAsync(
            new RecordDirectoryReadInput
            {
                Status = result.Status.ToString(),
                Message = result.Message,
                RosterSize = rosterSize,
                Step = step.Ref()
            },
            ct);

        recorded.EnsureNoErrors(data => data.RecordDirectoryRead);

        return CheckStepOutcome.Done;
    }

    /// <summary>
    /// Reads the roster the way a sync does, and writes nothing. The check only needs to know whether the directory can
    /// be read with the credential, and how many people it lists.
    /// </summary>
    internal static async Task<(ProbeResult Result, int? RosterSize)> ProbeDirectoryAsync(IServiceProvider services, CancellationToken ct)
    {
        if (services.GetService<IDirectorySource>() is not { } source)
        {
            return (new ProbeResult(VerificationStatus.Misconfigured,
                "This worker reads no directory: platform:directory names the source it reads."), null);
        }

        // Read as the Directory Synchronizer, the account a sync reads the directory as. A check runs as the Execution
        // Agent, whose role holds no directory token, so the broker refused it and a credential the sync read with
        // fine showed as Unauthorized. The Execution Agent is not given the token: it also reaches cloud accounts.
        var reader = BuiltInServiceAccounts.DirectorySynchronizer;

        if (services.GetKeyedService<ServiceAccountTokenSource>(reader.ClientId) is null)
        {
            return (new ProbeResult(VerificationStatus.Misconfigured,
                $"This worker holds no key for the {reader.Name}, which reads the directory, so it cannot read it."), null);
        }

        try
        {
            using var asReader = ServiceAccountScope.Enter(reader);

            var members = await source.ListMembersAsync(ct);
            return (new ProbeResult(VerificationStatus.Reachable, $"Read {members.Count} members from {source.Name}."), members.Count);
        }
        catch (DirectoryCredentialRefusedException refused)
        {
            return (new ProbeResult(VerificationStatus.Unauthorized, refused.Message), null);
        }
        catch (DirectoryRefusedException refused) when (refused.IsCredential)
        {
            return (new ProbeResult(VerificationStatus.Unauthorized, refused.Message), null);
        }
        catch (Exception failure) when (failure is HttpRequestException or InvalidOperationException or DirectoryRateLimitedException)
        {
            return (new ProbeResult(VerificationStatus.Unreachable, failure.Message), null);
        }
    }

    private async Task<ProbeResult> ProbeSourceAccessAsync(IIssueCredentialForCheck_IssueCredentialForCheck_CredentialCheckRequests check, CancellationToken ct) =>
        check switch
        {
            // An organisation's address is not a repository anything can be fetched from, so there is nothing to
            // present the token at — and nothing left to prove: GitHub minting it proved the key and the
            // installation for that organisation.
            IIssuedSourceCheckFields { Access: { CredentialType: "GitHubApp" } app, NamedByBlueprint: false } => new ProbeResult(
                VerificationStatus.Reachable,
                $"GitHub issued {app.CredentialName} an installation token for {check.Address}. No blueprint fetches "
                + "from under this prefix yet, so no repository was read with it."),

            IIssuedSourceCheckFields issued when ArtifactAccess.ToCredential(issued.Access) is { } credential =>
                await sourceAccess.ProbeAsync(
                    issued.SourceType, issued.UrlPrefixes, check.Address, issued.NamedByBlueprint, credential, ct),

            // Refused before anything could be presented — a GitHub App not installed for that owner. That refusal
            // is the answer.
            IRefusedSourceCheckFields refused => new ProbeResult(
                Enum.TryParse<VerificationStatus>(refused.Status, out var status) ? status : VerificationStatus.Misconfigured,
                refused.Message),

            _ => new ProbeResult(VerificationStatus.Misconfigured, "The Orchestrator issued nothing to present.")
        };

    /// <summary>The type of source a check is for; null for the directory's.</summary>
    private static string? SourceTypeOf(IIssueCredentialForCheck_IssueCredentialForCheck_CredentialCheckRequests check) => check switch
    {
        IIssuedSourceCheckFields issued => issued.SourceType,
        IRefusedSourceCheckFields refused => refused.SourceType,
        _ => null
    };

    // ── Steps ──

    private async Task<CheckStepOutcome> PassAsync(WorkflowStep step, string reason, CancellationToken ct)
    {
        await orchestrator.PassStepAsync(step, reason, ct);
        return new CheckStepOutcome(Inactive: reason);
    }

    /// <summary>Ends the step because its subject is gone, which ends every step after it the same way.</summary>
    private async Task<CheckStepOutcome> GoneAsync(WorkflowStep step, string reason, CancellationToken ct)
    {
        await orchestrator.PassStepAsync(step, reason, ct);
        return new CheckStepOutcome(Inactive: reason, Gone: true);
    }
}
