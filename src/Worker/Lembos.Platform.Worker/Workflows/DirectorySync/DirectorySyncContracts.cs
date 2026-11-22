using Lembos.Platform.Worker.Workflows.DirectorySync.Configuration;

namespace Lembos.Platform.Worker.Workflows.DirectorySync;

public static class DirectorySyncActivityNames
{
    public const string FetchRoster = "directory-fetch-roster";
    public const string ListProvisioned = "directory-list-provisioned";
    public const string ProvisionMember = "directory-provision-member";
    public const string ArchiveMember = "directory-archive-member";
    public const string ReconcileMembers = "directory-reconcile-members";
    public const string RecordRead = "directory-record-read";
    public const string RegisterArrival = "directory-register-arrival";
    public const string RequestRead = "directory-request-read";

    /// <summary>
    /// The error type of a read that failed because of the credential, not the network. It is never retried.
    /// </summary>
    public const string CredentialRefused = "DirectoryCredentialRefused";

    /// <summary>The directory's rate limit, retried after the wait it states.</summary>
    public const string RateLimited = "DirectoryRateLimited";
}

/// <summary>What reading the roster found, for the credential's page and for Identity's refusals at sign-in.</summary>
/// <param name="Status">
/// A <c>VerificationStatus</c>: <c>Reachable</c>, <c>Unauthorized</c> or <c>Unreachable</c>.
/// </param>
/// <param name="Message">Why it failed, when it did.</param>
/// <param name="RosterSize">How many people the read listed. Null when it failed.</param>
public sealed record DirectoryRead(string Status, string? Message, int? RosterSize);

/// <summary>
/// What one run of the sync is told to do.
/// </summary>
/// <param name="Provider">The directory to reconcile, matching the external login provider name.</param>
/// <remarks>
/// The guard is part of the argument, not read from configuration in the workflow. So a replay reaches the decision
/// already in the history, and the history shows the thresholds the run used. One record rather than separate
/// parameters, so a field can be added without changing the workflow's signature, which a replay would not survive.
/// </remarks>
public sealed record DirectorySyncRequest(string Provider, DeprovisioningGuardConfig Guard);

/// <summary>
/// One person as the directory describes them, on the wire between workflow and activity.
/// </summary>
public sealed record RosterMember(
    string ExternalId,
    string Email,
    string DisplayName,
    string? AvatarUrl = null,
    string? ProfileUrl = null,
    IReadOnlyList<string>? Roles = null);

public sealed record ProvisionedAccount(Guid Id, string ExternalId, string Status);

/// <summary>What one run of the sync did, returned so the workflow's history shows it.</summary>
/// <param name="Reconciled">
/// How many people the platform already knew were written again from the directory, whether or not anything changed.
/// </param>
public sealed record DirectorySyncResult(
    int RosterSize,
    int Provisioned,
    int Archived,
    bool DeprovisioningRefused,
    int Reconciled = 0);

