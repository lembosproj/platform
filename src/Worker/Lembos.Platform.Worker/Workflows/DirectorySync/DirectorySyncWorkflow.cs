using Temporalio.Common;
using Temporalio.Exceptions;
using Temporalio.Workflows;

namespace Lembos.Platform.Worker.Workflows.DirectorySync;

/// <summary>
/// Reconciles the platform's principals against the external directory.
/// </summary>
/// <remarks>
/// It owns both writes, the Identity account and the Orchestrator principal, so no local commit comes before it and
/// it needs no trigger row (ADR007, ADR010).
/// </remarks>
[Workflow]
public class DirectorySyncWorkflow
{
    private static readonly ActivityOptions Roster = new()
    {
        StartToCloseTimeout = TimeSpan.FromMinutes(5),
        RetryPolicy = new RetryPolicy
        {
            InitialInterval = TimeSpan.FromSeconds(30),
            BackoffCoefficient = 2,
            // For a network fault. A rate limit sets its own delay from what the directory states, up to GitHub's hour.
            MaximumInterval = TimeSpan.FromMinutes(10),
            MaximumAttempts = 6
        }
    };

    /// <summary>For recording what a read found: it is quick, and not worth holding up the run for.</summary>
    private static readonly ActivityOptions Report = new()
    {
        StartToCloseTimeout = TimeSpan.FromMinutes(1),
        RetryPolicy = new RetryPolicy { MaximumAttempts = 3 }
    };

    private static readonly ActivityOptions Write = new()
    {
        StartToCloseTimeout = TimeSpan.FromMinutes(2),
        RetryPolicy = new RetryPolicy { MaximumAttempts = 5 }
    };

    [WorkflowRun]
    public async Task<DirectorySyncResult> RunAsync(DirectorySyncRequest request)
    {
        var provider = request.Provider;

        IReadOnlyList<RosterMember> roster;

        try
        {
            roster = await Workflow.ExecuteActivityAsync(
                (DirectorySyncActivities activities) => activities.FetchRosterAsync(provider), Roster);
        }
        catch (ActivityFailureException failure)
        {
            // Recorded before the run fails, so the credential's page and a refused sign-in say why the directory has
            // stopped being read, rather than only a failed workflow nobody is watching (ADR010).
            var refused = failure.InnerException is ApplicationFailureException
            {
                ErrorType: DirectorySyncActivityNames.CredentialRefused
            };

            await Workflow.ExecuteActivityAsync(
                (DirectorySyncActivities activities) => activities.RecordReadAsync(
                    provider,
                    new DirectoryRead(refused ? "Unauthorized" : "Unreachable", (failure.InnerException ?? failure).Message, null)),
                Report);

            throw;
        }

        await Workflow.ExecuteActivityAsync(
            (DirectorySyncActivities activities) => activities.RecordReadAsync(
                provider, new DirectoryRead("Reachable", null, roster.Count)),
            Report);

        var known = await Workflow.ExecuteActivityAsync(
            (DirectorySyncActivities activities) => activities.ListProvisionedAsync(provider), Roster);

        var rosterIds = roster.Select(member => member.ExternalId).ToHashSet(StringComparer.Ordinal);

        // Joiners are the people the directory lists that this platform has no account for. Someone archived who
        // comes back still has an account, so they are among the people reconciled below, not a joiner.
        var joiners = roster
            .Where(member => !known.Any(account =>
                string.Equals(account.ExternalId, member.ExternalId, StringComparison.Ordinal)))
            .ToList();

        var leavers = known
            .Where(account => account.Status != "Disabled" && !rosterIds.Contains(account.ExternalId))
            .ToList();

        var provisioned = 0;
        foreach (var member in joiners)
        {
            await Workflow.ExecuteActivityAsync(
                (DirectorySyncActivities activities) => activities.ProvisionMemberAsync(provider, member), Write);

            provisioned++;
        }

        // The guard runs against the accounts still considered active, not the whole history — an archived
        // account is already gone and must not count towards the evidence that something looks wrong.
        var activeCount = known.Count(account => account.Status != "Disabled");

        // From the argument, so this run's thresholds are in its own history and a replay reaches the same
        // verdict. Read from configuration here, they could change between the run and its replay.
        var guard = request.Guard;

        if (!guard.Permits(activeCount, leavers.Count))
        {
            Workflow.Logger.LogError(
                "Refusing to archive {Leavers} of {Active} accounts from {Provider}: the roster shrank by "
                + "more than the guard permits, which is more likely a truncated read than a departure.",
                leavers.Count, activeCount, provider);

            return new DirectorySyncResult(roster.Count, provisioned, Archived: 0, DeprovisioningRefused: true);
        }

        var archived = 0;
        foreach (var leaver in leavers)
        {
            await Workflow.ExecuteActivityAsync(
                (DirectorySyncActivities activities) => activities.ArchiveMemberAsync(leaver.Id), Write);

            archived++;
        }

        // ── Everyone else ──
        // Joiners were written a moment ago with everything the directory said; these are the people the
        // platform already had. Their name, address and roles are the directory's, and all three change while
        // a person stays exactly the same — so a sync that only added and removed people would leave the
        // roster correct and every record in it slowly wrong.
        var onboarded = joiners.Select(member => member.ExternalId).ToHashSet(StringComparer.Ordinal);

        var existing = roster.Where(member => !onboarded.Contains(member.ExternalId)).ToList();

        var reconciled = 0;

        // Chunked in the workflow rather than inside the activity, so each activity's payload is bounded by a
        // constant instead of by the size of the company — and a retry redoes one chunk rather than all of it.
        foreach (var chunk in existing.Chunk(ReconciliationChunk))
        {
            reconciled += await Workflow.ExecuteActivityAsync(
                (DirectorySyncActivities activities) => activities.ReconcileMembersAsync(provider, chunk),
                Write);
        }

        return new DirectorySyncResult(
            roster.Count, provisioned, archived, DeprovisioningRefused: false, Reconciled: reconciled);
    }

    /// <summary>
    /// How many people one reconciliation activity is handed: few enough that a payload stays well inside Temporal's
    /// limits and a failure redoes little, many enough that 500 people take ten activities, not 500.
    /// </summary>
    private const int ReconciliationChunk = 50;

    /// <summary>A stable id per provider, so two runs for the same directory cannot overlap.</summary>
    public static string WorkflowIdFor(string provider) => $"directory-sync-{provider.ToLowerInvariant()}";
}
