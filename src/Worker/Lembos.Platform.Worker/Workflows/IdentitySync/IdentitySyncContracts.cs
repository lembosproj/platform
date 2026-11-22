namespace Lembos.Platform.Worker.Workflows.IdentitySync;

public static class IdentitySyncActivityNames
{
    public const string ReadUser = "identity-sync-read-user";
    public const string ProvisionAccount = "identity-sync-provision-account";
    public const string SendInvitation = "identity-sync-send-invitation";
    public const string PushProfile = "identity-sync-push-profile";
    public const string PushRoles = "identity-sync-push-roles";
    public const string PushStatus = "identity-sync-push-status";
    public const string ReadRole = "identity-sync-read-role";
    public const string PushRole = "identity-sync-push-role";
    public const string ActivateUser = "identity-sync-activate-user";
    public const string SyncServiceAccount = "identity-sync-service-account";
}

/// <param name="ConcurrencyToken">
/// The role's concurrency token when it was read. The role sync confirms it once Identity holds the role. Null when the
/// role travels inside a person's sync, which confirms the person instead.
/// </param>
public sealed record SyncedRole(
    Guid Id,
    string Name,
    IReadOnlyList<string> Permissions,
    long? ConcurrencyToken = null,
    bool AwaitsIdentitySync = false);

/// <summary>Everything Identity holds a copy of, as the Orchestrator holds it now.</summary>
/// <param name="Found">
/// False when the user no longer exists. It is reported, not thrown, so a workflow for somebody since removed finishes
/// quietly instead of using up its retries against a missing record.
/// </param>
/// <param name="Status"><c>Invited</c>, <c>Active</c> or <c>Archived</c>.</param>
/// <param name="ConcurrencyToken">
/// The concurrency token of the Orchestrator's record when it was read. Every push carries it, so Identity keeps the
/// newer read whichever push lands last (ADR007). Null in a run started before it was read, whose pushes are then
/// applied as they come.
/// </param>
/// <param name="AwaitsIdentitySync">
/// Whether a role or status change waits for this sync to carry it, which the sync then confirms. False in a run
/// started before it was read; the next sync confirms that change.
/// </param>
public sealed record SyncedUser(
    bool Found,
    Guid Id,
    string Name,
    string Email,
    string Status,
    IReadOnlyList<SyncedRole> Roles,
    long? ConcurrencyToken = null,
    bool AwaitsIdentitySync = false)
{
    public static SyncedUser Missing(Guid id) => new(false, id, string.Empty, string.Empty, string.Empty, []);
}

public sealed record UserSyncResult(bool Skipped, string Status, int Roles);

/// <param name="Created">False when the account already existed — a redelivery, or a second invitation.</param>
public sealed record ProvisioningResult(bool Created, bool Invited);

public sealed record RoleSyncResult(bool Skipped, int Permissions);

public sealed record ActivationResult(bool Activated);

/// <param name="CredentialCarried">Whether a changed key set was handed to Identity and confirmed on this run.</param>
public sealed record ServiceAccountSyncResult(bool Skipped, string Status, int Roles, bool CredentialCarried);
