using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Organization.ServiceAccount;

public record ServiceAccountCreatedDomainEvent(
    Guid ServiceAccountId,
    string Name) : IDomainEvent
{
    public Guid EntityId => ServiceAccountId;
    public string EntityType => OrganizationEntityTypes.ServiceAccount;
    public string EventName => "service-account-created";

    public string Describe() => $"Created as {Name}";
}

/// <remarks>
/// Scope grants are audited individually rather than as a replaced set, because "who gave this integration
/// access to that part of the estate, and when" is the question asked after an incident.
/// </remarks>
public record ServiceAccountScopeGrantedDomainEvent(
    Guid ServiceAccountId,
    Guid GroupId) : IDomainEvent
{
    public Guid EntityId => ServiceAccountId;
    public string EntityType => OrganizationEntityTypes.ServiceAccount;
    public string EventName => "service-account-scope-granted";

    public string Describe() => "Granted reach over a group and everything below it";
}

public record ServiceAccountScopeRevokedDomainEvent(
    Guid ServiceAccountId,
    Guid GroupId) : IDomainEvent
{
    public Guid EntityId => ServiceAccountId;
    public string EntityType => OrganizationEntityTypes.ServiceAccount;
    public string EventName => "service-account-scope-revoked";

    public string Describe() => "Reach over a group and everything below it revoked";
}

public record ServiceAccountOrganizationReachGrantedDomainEvent(Guid ServiceAccountId) : IDomainEvent
{
    public Guid EntityId => ServiceAccountId;
    public string EntityType => OrganizationEntityTypes.ServiceAccount;
    public string EventName => "service-account-organization-reach-granted";

    public string Describe() => "Granted reach over the whole organisation";
}

public record ServiceAccountOrganizationReachRevokedDomainEvent(Guid ServiceAccountId) : IDomainEvent
{
    public Guid EntityId => ServiceAccountId;
    public string EntityType => OrganizationEntityTypes.ServiceAccount;
    public string EventName => "service-account-organization-reach-revoked";

    public string Describe() => "Reach over the whole organisation revoked";
}

public record ServiceAccountRoleAssignedDomainEvent(
    Guid ServiceAccountId,
    Guid RoleId,
    string RoleName) : IDomainEvent
{
    public Guid EntityId => ServiceAccountId;
    public string EntityType => OrganizationEntityTypes.ServiceAccount;
    public string EventName => "service-account-role-assigned";

    public string Describe() => $"Given the {RoleName} role";
}

public record ServiceAccountRoleRemovedDomainEvent(
    Guid ServiceAccountId,
    Guid RoleId,
    string RoleName) : IDomainEvent
{
    public Guid EntityId => ServiceAccountId;
    public string EntityType => OrganizationEntityTypes.ServiceAccount;
    public string EventName => "service-account-role-removed";

    public string Describe() => $"The {RoleName} role taken away";
}

public record ServiceAccountArchivedDomainEvent(
    Guid ServiceAccountId,
    Guid? ArchivedById) : IDomainEvent
{
    public Guid EntityId => ServiceAccountId;
    public string EntityType => OrganizationEntityTypes.ServiceAccount;
    public string EventName => "service-account-archived";

    public string Describe() => "Archived, revoking what it held";
}

public record ServiceAccountRestoredDomainEvent(
    Guid ServiceAccountId,
    Guid? RestoredById) : IDomainEvent
{
    public Guid EntityId => ServiceAccountId;
    public string EntityType => OrganizationEntityTypes.ServiceAccount;
    public string EventName => "service-account-restored";

    public string Describe() => "Restored from the archive";
}

/// <summary>Identity holds the key set now in force.</summary>
public record ServiceAccountProvisionedDomainEvent(Guid ServiceAccountId) : IDomainEvent
{
    public Guid EntityId => ServiceAccountId;
    public string EntityType => OrganizationEntityTypes.ServiceAccount;
    public string EventName => "service-account-provisioned";

    public string Describe() => "Identity now holds the keys in force";
}

/// <summary>
/// A public key that the machine may now sign its assertions with. The event does not carry the key, though it is
/// public.
/// </summary>
public record ServiceAccountKeyAddedDomainEvent(Guid ServiceAccountId, string KeyId) : IDomainEvent
{
    public Guid EntityId => ServiceAccountId;
    public string EntityType => OrganizationEntityTypes.ServiceAccount;
    public string EventName => "service-account-key-added";

    public string Describe() => $"Signing key {KeyId} added";
}

public record ServiceAccountKeyRemovedDomainEvent(Guid ServiceAccountId, string KeyId) : IDomainEvent
{
    public Guid EntityId => ServiceAccountId;
    public string EntityType => OrganizationEntityTypes.ServiceAccount;
    public string EventName => "service-account-key-removed";

    public string Describe() => $"Signing key {KeyId} removed";
}
