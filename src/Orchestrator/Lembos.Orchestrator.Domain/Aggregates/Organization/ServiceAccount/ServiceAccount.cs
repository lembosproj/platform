using Lembos.Core.Authorization;
using Lembos.Core.Organization;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Roles;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Organization.ServiceAccount;

/// <summary>
/// A machine that acts on the platform: the platform's own background work, a CI integration, or an agent.
/// </summary>
/// <remarks>
/// Never a member of a group. It is granted reach over named group subtrees instead, so reorganizing a team does not
/// move its authority. Its permissions come from roles on <see cref="Principal"/>, as a person's do.
/// </remarks>
public class ServiceAccount : Principal, IAggregateRoot
{
    // Explicit scope grant. Ids rather than a navigation to Group, because this is a grant over a subtree
    // rather than a relationship with one — and a group being deleted must not silently widen or narrow it.
    private readonly List<Guid> _scopeGroupIds = [];
    public IReadOnlyCollection<Guid> ScopeGroupIds => _scopeGroupIds.AsReadOnly();

    /// <summary>
    /// Reaches everything, whatever the scope grant. Set only on the platform's own seeded principal, never on an
    /// account created at runtime.
    /// </summary>
    public bool HasUnboundedReach { get; private set; }

    /// <summary>
    /// Reaches every group, including ones created after the grant, instead of only <see cref="ScopeGroupIds"/>.
    /// </summary>
    /// <remarks>
    /// The default for the platform's own background machines. They act on work that a person with reach already
    /// asked for, so narrowing them protects nothing in a single-worker installation.
    /// </remarks>
    public bool ReachesWholeOrganization { get; private set; }

    /// <summary>
    /// May only act on behalf of a user, never alone. The token endpoint refuses a <c>client_credentials</c> request
    /// from such an account.
    /// </summary>
    public bool RequiresDelegation { get; private set; }

    /// <summary>
    /// The OAuth client this account authenticates as. Null only for the platform's own principal, which
    /// never obtains a token.
    /// </summary>
    /// <remarks>
    /// Held here as well as in Identity, because this side mints it for an owned account, and the page that hands a
    /// team its credential shows it without asking another service.
    /// </remarks>
    public string? ClientId { get; private set; }

    /// <summary>
    /// The team this machine serves, for an account created at runtime. Null for the accounts the platform
    /// declares.
    /// </summary>
    public Guid? OwnerGroupId { get; private set; }

    // The public keys an owned account signs its assertions with (RFC 7523). Public material only: the
    // private half is minted and handed over once, or never seen at all. A converted column rather than a
    // table, because the set is small, read whole, and only ever replaced whole on Identity's side.
    private readonly List<ServiceAccountKey> _keys = [];
    public IReadOnlyCollection<ServiceAccountKey> Keys => _keys.AsReadOnly();

    /// <summary>
    /// When a key was last added or removed. Identity's confirmation is keyed on this stamp, and a rotation policy
    /// reads it.
    /// </summary>
    public DateTimeOffset? CredentialIssuedAt { get; private set; }

    /// <summary>When Identity last confirmed holding the credential stamped <see cref="CredentialIssuedAt"/>.</summary>
    public DateTimeOffset? ProvisionedAt { get; private set; }

    /// <summary>
    /// Whether the platform declares this account, as opposed to a team having created it.
    /// </summary>
    /// <remarks>
    /// Derived from the reserved ids rather than stored, so a row cannot disagree with <c>BuiltInServiceAccounts</c>.
    /// </remarks>
    public bool IsDeclared => BuiltInServiceAccounts.Declares(Id);

    /// <summary>Whether Identity's last confirmation is older than the last change to the key set.</summary>
    public bool AwaitsProvisioning =>
        CredentialIssuedAt is { } changed && (ProvisionedAt is null || ProvisionedAt < changed);

    // EF Core
    protected ServiceAccount() { }

    public ServiceAccount(
        string name,
        Guid createdById,
        string? description = null,
        bool requiresDelegation = false,
        IEnumerable<Guid>? scopeGroupIds = null,
        Guid? id = null,
        bool reachesWholeOrganization = false,
        string? clientId = null)
        : base(name, description, createdById, id)
    {
        SetStatus(PrincipalStatus.Active);
        RequiresDelegation = requiresDelegation;
        ReachesWholeOrganization = reachesWholeOrganization;
        ClientId = clientId;

        if (scopeGroupIds is not null) _scopeGroupIds.AddRange(scopeGroupIds.Distinct());

        RaiseDomainEvent(new ServiceAccountCreatedDomainEvent(Id, name));
    }

    /// <summary>
    /// A machine a team owns: a CI system, an integration.
    /// </summary>
    /// <remarks>
    /// Reaches its owner's subtree from the start, and nothing more. It always acts on its own, because a team's CI
    /// has no person to act for.
    /// </remarks>
    public static ServiceAccount CreateOwned(
        string name,
        string clientId,
        Guid ownerGroupId,
        ServiceAccountKey key,
        Guid? createdById,
        string? description = null)
    {
        if (string.IsNullOrWhiteSpace(clientId))
            throw new OrchestratorDomainException("A service account needs a client id to authenticate as.");

        var account = new ServiceAccount(
            name,
            createdById ?? PlatformPrincipal.Id,
            description,
            scopeGroupIds: [ownerGroupId],
            clientId: clientId.Trim())
        {
            OwnerGroupId = ownerGroupId,
            CredentialIssuedAt = key.AddedAt
        };

        account._keys.Add(key);
        return account;
    }

    /// <summary>How many keys an account may hold: enough to rotate with overlap, few enough to review.</summary>
    public const int MaximumKeys = 5;

    /// <summary>Lets the machine sign its assertions with one more key. The others keep working.</summary>
    public void AddKey(ServiceAccountKey key, Guid? modifiedById)
    {
        RequireOwned("Its credential is configured where it is deployed, not managed here.");

        if (Status is PrincipalStatus.Archived)
            throw new OrchestratorDomainException($"Service account '{Id}' is archived; restore it before giving it a key.");

        if (_keys.Any(existing => existing.KeyId == key.KeyId))
            throw new OrchestratorDomainException($"Service account '{Id}' already holds the key {key.KeyId}.");

        if (_keys.Count >= MaximumKeys)
            throw new OrchestratorDomainException(
                $"Service account '{Id}' already holds {MaximumKeys} keys. Remove one it no longer signs with first.");

        _keys.Add(key);
        CredentialIssuedAt = key.AddedAt;
        Touch(modifiedById);
        RaiseDomainEvent(new ServiceAccountKeyAddedDomainEvent(Id, key.KeyId));
    }

    /// <summary>Stops a key verifying. Refused for the last key of an account still in service.</summary>
    /// <remarks>
    /// An active account with no key could obtain nothing, yet every page would show it as one that can. To take a
    /// machine out of service, archive it.
    /// </remarks>
    public void RemoveKey(string keyId, Guid? modifiedById, DateTimeOffset at)
    {

        var key = _keys.FirstOrDefault(existing => existing.KeyId == keyId)
            ?? throw new OrchestratorDomainException($"Service account '{Id}' holds no key {keyId}.");

        if (_keys.Count == 1 && Status is not PrincipalStatus.Archived)
            throw new OrchestratorDomainException(
                $"'{Name}' would be left with no key while still in service. Add its next key first, or archive it.");

        _keys.Remove(key);
        CredentialIssuedAt = at;
        Touch(modifiedById);
        RaiseDomainEvent(new ServiceAccountKeyRemovedDomainEvent(Id, keyId));
    }

    /// <summary>
    /// Records that Identity holds the key set stamped <paramref name="issuedAt"/>.
    /// </summary>
    /// <remarks>
    /// Keyed on the stamp, because a key change can land between the sync reading the set and confirming it. The
    /// newer set stays pending for the next sync.
    /// </remarks>
    public void ConfirmProvisioned(DateTimeOffset issuedAt, DateTimeOffset at)
    {
        if (!AwaitsProvisioning || CredentialIssuedAt != issuedAt)
            return;

        ProvisionedAt = at;
        RaiseDomainEvent(new ServiceAccountProvisionedDomainEvent(Id));
    }

    // Everything a declared account is comes from code and configuration, reconciled on every start. A change
    // made here would be undone by the next restart at best, and at worst — a secret, a role — would leave the
    // two services describing one machine differently.
    private void RequireOwned(string because)
    {
        if (IsDeclared)
            throw new OrchestratorDomainException($"'{Name}' is declared by the platform. {because}");
    }

    /// <summary>
    /// The platform itself. Only the seeder calls this, and it is the only way to get unbounded reach.
    /// </summary>
    public static ServiceAccount CreatePlatform(Guid id, string name, string? description = null)
    {
        // Its own author: the platform principal is the first row, so there is nobody else to credit, and a
        // null author would make it the single exception to "every write has an author".
        var account = new ServiceAccount(name, createdById: id, description: description, id: id)
        {
            HasUnboundedReach = true
        };

        account.ClearDomainEvents();
        return account;
    }

    /// <summary>Grants reach over a group's subtree.</summary>
    public void GrantScope(Guid groupId, Guid? modifiedById)
    {
        RequireNarrowable();

        if (_scopeGroupIds.Contains(groupId)) return;

        _scopeGroupIds.Add(groupId);
        Touch(modifiedById);
        RaiseDomainEvent(new ServiceAccountScopeGrantedDomainEvent(Id, groupId));
    }

    /// <summary>Revokes reach over a group's subtree.</summary>
    public void RevokeScope(Guid groupId, Guid? modifiedById)
    {
        if (!_scopeGroupIds.Remove(groupId)) return;

        Touch(modifiedById);
        RaiseDomainEvent(new ServiceAccountScopeRevokedDomainEvent(Id, groupId));
    }

    /// <summary>Lets the account reach every group, not only its granted subtrees.</summary>
    public void GrantOrganizationReach(Guid? modifiedById)
    {
        RequireNarrowable();

        if (ReachesWholeOrganization) return;

        ReachesWholeOrganization = true;
        Touch(modifiedById);
        RaiseDomainEvent(new ServiceAccountOrganizationReachGrantedDomainEvent(Id));
    }

    /// <summary>Narrows the account to its granted subtrees, which may be none.</summary>
    public void RevokeOrganizationReach(Guid? modifiedById)
    {
        RequireNarrowable();

        if (!ReachesWholeOrganization) return;

        ReachesWholeOrganization = false;
        Touch(modifiedById);
        RaiseDomainEvent(new ServiceAccountOrganizationReachRevokedDomainEvent(Id));
    }

    // The platform principal's reach is the bypass, not a grant: there is nothing for a grant to add to it,
    // and a revocation that appeared to succeed while it went on reaching everything would be worse than
    // a refusal.
    private void RequireNarrowable()
    {
        if (HasUnboundedReach)
            throw new OrchestratorDomainException(
                "The platform's own principal reaches everything by definition; its reach cannot be granted or narrowed.");
    }

    /// <remarks>
    /// Refuses a machine-only role on an owned account. Whoever holds its key holds its roles, so it holds only what a
    /// person could.
    /// </remarks>
    public void AssignRole(Role role, Guid? assignedById)
    {
        if (!IsDeclared && role.IsMachineOnly)
        {
            throw new OrchestratorDomainException(
                $"Role '{role.Name}' grants {string.Join(", ", role.InternalPermissions)}, which only the "
                + "platform's own service accounts may hold.");
        }

        if (!TryAddRole(role)) return;

        Touch(assignedById);
        RaiseDomainEvent(new ServiceAccountRoleAssignedDomainEvent(Id, role.Id, role.Name));
    }

    public void RemoveRole(Guid roleId, Guid? modifiedById)
    {
        if (TryRemoveRole(roleId) is not { } removed) return;

        Touch(modifiedById);
        RaiseDomainEvent(new ServiceAccountRoleRemovedDomainEvent(Id, roleId, removed.Name));
    }

    /// <summary>Takes the account out of service. Identity stops issuing it tokens once the sync lands.</summary>
    public void Archive(Guid? modifiedById)
    {
        if (HasUnboundedReach)
            throw new OrchestratorDomainException("The platform's own principal cannot be archived.");

        RequireOwned("It is retired by removing its declaration, not archived.");

        if (Status is PrincipalStatus.Archived)
            throw new OrchestratorDomainException($"Service account '{Id}' is already archived.");

        SetStatus(PrincipalStatus.Archived);
        Touch(modifiedById);
        RaiseDomainEvent(new ServiceAccountArchivedDomainEvent(Id, modifiedById));
    }

    public void Restore(Guid? modifiedById)
    {
        if (Status is not PrincipalStatus.Archived)
            throw new OrchestratorDomainException($"Service account '{Id}' is not archived.");

        SetStatus(PrincipalStatus.Active);
        Touch(modifiedById);
        RaiseDomainEvent(new ServiceAccountRestoredDomainEvent(Id, modifiedById));
    }
}
