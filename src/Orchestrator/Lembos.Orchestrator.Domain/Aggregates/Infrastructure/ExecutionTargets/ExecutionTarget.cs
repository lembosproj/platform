using Lembos.Core;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Organization;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;

/// <summary>
/// Something the platform is connected to and runs work against: a cloud account or a Kubernetes cluster. There is an
/// entity per <see cref="ExecutionTargetType"/>, and its <see cref="Origin"/> says how it came to be (see ADR011).
/// </summary>
public abstract class ExecutionTarget : OwnedEntity<Principal, Group>, IAggregateRoot, IHasQualifiedName
{
    public QualifiedName Name { get; private set; } = null!;

    /// <summary>Its entity's type says the same. It is kept as the column that tells the types apart.</summary>
    public ExecutionTargetType Type { get; private set; }

    public string? Description { get; private set; }

    public abstract ExecutionTargetConnection Connection { get; }

    /// <summary>
    /// The method its credential is presented by, or the exchange through its parent's credential. It is always one its
    /// type allows (<see cref="ExecutionTargetTypeRules.Allows"/>).
    /// </summary>
    public CredentialMethod Method { get; private set; }

    public ExecutionTargetStatus Status { get; private set; }

    public ExecutionTargetTypeRules Rules => ExecutionTargetTypeRules.Of(Type);

    /// <summary>The provider token a module's provider block is written against.</summary>
    public string Provider => Rules.Provider;

    // ── Where it came from ──

    public TargetOrigin Origin =>
        (TargetOrigin?)Registered ?? Generated
        ?? throw new InvalidOperationException($"Execution target '{Name}' has no origin.");

    /// <summary>Its <see cref="Origin"/> when somebody registered it, else null.</summary>
    public RegisteredOrigin? Registered { get; private set; }

    /// <summary>Its <see cref="Origin"/> when an environment blueprint built it, else null.</summary>
    public GeneratedOrigin? Generated { get; private set; }

    public bool IsGenerated => Generated is not null;

    // ── Verification: an observation, writable forever ──

    public VerificationStatus VerificationStatus { get; private set; }
    public DateTimeOffset? VerifiedAt { get; private set; }
    public string? VerificationMessage { get; private set; }

    /// <summary>When a check was last asked for that has not answered yet. Null when nothing is open.</summary>
    /// <remarks>
    /// Not a "checking" value of <see cref="VerificationStatus"/>, because asking again does not make the last answer
    /// untrue. An unchanged target stays Reachable while it is checked again.
    /// </remarks>
    public DateTimeOffset? CheckRequestedAt { get; private set; }

    /// <summary>Who made the latest ask, so the check it starts is theirs. Null when the platform asked.</summary>
    public Guid? CheckRequestedById { get; private set; }

    public bool IsCheckPending => CheckRequestedAt is not null;

    private readonly List<string> _capabilities = [];
    public IReadOnlyList<string> Capabilities => _capabilities.AsReadOnly();

    // EF Core
    private protected ExecutionTarget() { }

    private protected ExecutionTarget(Basics basics, ExecutionTargetConnection connection)
        : base(basics.OwnerId, basics.CreatedById)
    {
        if (basics.Name is null)
            throw new OrchestratorDomainException("Execution target name is required.");

        EnsureMethodFits(connection.Type, basics.Method);

        Id = Guid.CreateVersion7();
        Name = basics.Name;
        Type = connection.Type;
        Method = basics.Method;
        Description = basics.Description;
        Status = ExecutionTargetStatus.Active;
        VerificationStatus = VerificationStatus.Unknown;

        ReplaceCapabilitiesInternal(basics.Capabilities);
    }

    internal sealed record Basics(
        QualifiedName Name,
        CredentialMethod Method,
        Guid OwnerId,
        string? Description,
        IEnumerable<string>? Capabilities,
        Guid? CreatedById);

    // ── Registered or generated ──

    /// <param name="ownerChain">
    /// <paramref name="ownerId"/> and every group above it. A target uses only a credential whose owner reaches it.
    /// </param>
    /// <param name="stateStore">Refused unless the target's type is the one that keeps this type of store.</param>
    public static ExecutionTarget Register(
        QualifiedName name,
        ExecutionTargetConnection connection,
        Credential credential,
        IReadOnlyCollection<Guid> ownerChain,
        Guid ownerId,
        string? description,
        IEnumerable<string>? capabilities,
        StateStore? stateStore,
        Guid? createdById)
    {
        ArgumentNullException.ThrowIfNull(connection);

        var method = MethodOf(credential);
        EnsureReaches(credential, ownerChain);
        EnsureSameCloud(name, connection, credential.Identity.CloudName);
        EnsureOwnAccount(name, connection, credential.Identity);

        var target = Create(
            new Basics(name, method, ownerId, description, capabilities, createdById), connection, stateStore);
        target.Registered = new RegisteredOrigin(credential.Id, credential.Identity.CloudName);

        target.RaiseDomainEvent(new ExecutionTargetRegisteredDomainEvent(
            target.Id, name.ToString(), target.Provider, target.Type.ToString(), method.ToString(), target.Capabilities));
        target.AskForCheck();

        return target;
    }

    /// <summary>A target an environment blueprint built, reached through <paramref name="parent"/>.</summary>
    /// <remarks>
    /// It takes its parent's capabilities. A cluster built inside an attested account runs inside that attestation, so
    /// a placement rule that matches the account should match the cluster too.
    /// </remarks>
    public static ExecutionTarget Generate(
        QualifiedName name,
        CredentialMethod method,
        ExecutionTargetConnection connection,
        ExecutionTarget parent,
        EntityRef generatedBy,
        Guid environmentId,
        string? slotName,
        Guid ownerId,
        string? description,
        Guid? createdById)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(generatedBy);
        EnsureExchange(method);
        EnsureRegisteredParent(parent, method);
        EnsureConnectionComplete(method, connection);

        var target = Create(
            new Basics(name, method, ownerId, description, parent.Capabilities, createdById), connection, stateStore: null);
        target.Generated = new GeneratedOrigin(parent.ToRef(), generatedBy, environmentId, slotName);

        target.RaiseDomainEvent(new ExecutionTargetGeneratedDomainEvent(
            target.Id, name.ToString(), target.Type.ToString(), parent.Id, environmentId, slotName));
        target.AskForCheck();

        return target;
    }

    private static ExecutionTarget Create(Basics basics, ExecutionTargetConnection connection, StateStore? stateStore)
    {
        if (stateStore is not null && stateStore.KeptBy != connection.Type)
            throw stateStore.RefusedBy(basics.Name, connection.Type);

        return connection switch
        {
            AwsAccountConnection account => new AwsAccountTarget(basics, account, stateStore as StateBucket),
            AzureSubscriptionConnection subscription => new AzureSubscriptionTarget(basics, subscription, stateStore as AzureStateStorage),
            GcpProjectConnection project => new GcpProjectTarget(basics, project, stateStore as GcsStateBucket),
            KubernetesClusterConnection cluster => new KubernetesClusterTarget(basics, cluster),
            CloudflareAccountConnection account => new CloudflareAccountTarget(basics, account),
            _ => throw new OrchestratorDomainException($"Invalid execution target type '{connection.Type}'.")
        };
    }

    /// <summary>Refuses a store that the target's type does not keep.</summary>
    public virtual void SetStateStore(StateStore? stateStore, Guid? modifiedByUserId)
    {
        if (stateStore is not null)
            throw stateStore.RefusedBy(Name, Type);
    }

    /// <summary>
    /// Refuses <paramref name="credential"/> for a target owned within <paramref name="ownerChain"/> when no target
    /// authenticates with it, or when its owner does not reach the target's owner. It is asked again when the owner
    /// moves, and at every session, because either owner may have moved since the credential was named.
    /// </summary>
    public static void EnsureMayName(Credential credential, IReadOnlyCollection<Guid> ownerChain)
    {
        _ = MethodOf(credential);
        EnsureReaches(credential, ownerChain);
    }

    public EntityRef ToRef() => EntityRef.To(InfrastructureEntityTypes.ExecutionTarget, Id);

    /// <summary>A draining target stays bound where it is, but takes no new work.</summary>
    public bool IsAcceptingWork => Status == ExecutionTargetStatus.Active;

    public bool HasCapability(string capability) =>
        _capabilities.Contains(capability, StringComparer.OrdinalIgnoreCase);

    public bool HasCapabilities(IEnumerable<string> required)
    {
        ArgumentNullException.ThrowIfNull(required);
        return required.All(HasCapability);
    }

    public bool IsVerified => VerificationStatus == VerificationStatus.Reachable;

    // ── Edited by hand, where somebody registered it ──

    public void Rename(QualifiedName newName, Guid? modifiedByUserId)
    {
        EnsureRegistered();

        if (newName is null)
            throw new OrchestratorDomainException("Execution target name is required.");
        if (Name == newName)
            return;

        var oldName = Name;
        Name = newName;
        Touch(modifiedByUserId);
        RaiseDomainEvent(new ExecutionTargetRenamedDomainEvent(Id, oldName.ToString(), newName.ToString()));
    }

    public void UpdateDescription(string? description, Guid? modifiedByUserId)
    {
        EnsureRegistered();

        if (Description == description)
            return;

        Description = description;
        Touch(modifiedByUserId);
        RaiseDomainEvent(new ExecutionTargetDescriptionChangedDomainEvent(Id, Name.ToString()));
    }

    /// <remarks>
    /// Separate from <see cref="ChangeCredential"/>, so that naming another credential cannot silently change which
    /// account is written to, and correcting an endpoint leaves the credential alone.
    /// </remarks>
    /// <param name="use">
    /// What is deployed on it now. While anything is, only a connection to the same place is allowed, because what was
    /// built would stay behind while the target leads elsewhere.
    /// </param>
    public void UpdateConnection(ExecutionTargetConnection connection, TargetUse use, Guid? modifiedByUserId)
    {
        var registered = EnsureRegistered();

        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(use);
        EnsureSameType(connection);
        EnsureSameCloud(Name, connection, registered.CredentialCloud);

        if (Connection == connection)
            return;

        if (use.IsInUse && !connection.NamesSamePlaceAs(Connection))
        {
            throw new OrchestratorDomainException(
                $"'{Name}' cannot be pointed at another place while {use.Describe()}. What was built there stays there, "
                + "and the target would lead somewhere else. Register the other place as a target of its own.");
        }

        Reconnect(connection);
        InvalidateVerification();
        Touch(modifiedByUserId);
        AskForCheck();
    }

    /// <summary>Names another credential. The new method must still be one the target's type allows.</summary>
    /// <remarks>
    /// Rotating a secret is the credential's own action, and it checks every target that names it. This method is for
    /// authenticating another way: a role instead of keys, or another account's key.
    /// </remarks>
    /// <param name="ownerChain">The target's owning group and every group above it.</param>
    public void ChangeCredential(Credential credential, IReadOnlyCollection<Guid> ownerChain, Guid? modifiedByUserId)
    {
        EnsureRegistered();

        var method = MethodOf(credential);
        EnsureMethodFits(Type, method);
        EnsureReaches(credential, ownerChain);
        EnsureSameCloud(Name, Connection, credential.Identity.CloudName);
        EnsureOwnAccount(Name, Connection, credential.Identity);

        var registered = new RegisteredOrigin(credential.Id, credential.Identity.CloudName);

        if (Registered == registered && Method == method)
            return;

        Registered = registered;
        Method = method;
        InvalidateVerification();
        Touch(modifiedByUserId);
        RaiseDomainEvent(new ExecutionTargetCredentialChangedDomainEvent(
            Id, Name.ToString(), method.ToString(), credential.Name.ToString()));
        AskForCheck();
    }

    /// <summary>
    /// Raises an event only when the set changes. Removing a capability can make an environment version that requires
    /// it unpublishable. It can also leave realised slots on a target that no longer meets what they were published
    /// against.
    /// </summary>
    public void ReplaceCapabilities(IEnumerable<string> capabilities, Guid? modifiedByUserId)
    {
        EnsureRegistered();

        var previous = Capabilities.ToList();
        ReplaceCapabilitiesInternal(capabilities);

        if (previous.SequenceEqual(Capabilities, StringComparer.OrdinalIgnoreCase))
            return;

        Touch(modifiedByUserId);
        RaiseDomainEvent(new ExecutionTargetCapabilitiesChangedDomainEvent(
            Id, Name.ToString(), previous, Capabilities));
    }

    public void SetDrainingStatus(string? reason, Guid? modifiedByUserId)
    {
        EnsureRegistered();

        if (Status == ExecutionTargetStatus.Decommissioned)
            throw new OrchestratorDomainException(
                $"Cannot drain decommissioned execution target '{Name}'.");
        if (Status == ExecutionTargetStatus.Draining)
            return;

        Status = ExecutionTargetStatus.Draining;
        Touch(modifiedByUserId);
        RaiseDomainEvent(new ExecutionTargetDrainingDomainEvent(Id, Name.ToString(), reason));
    }

    public void SetActiveStatus(Guid? modifiedByUserId)
    {
        EnsureRegistered();

        if (Status == ExecutionTargetStatus.Decommissioned)
            throw new OrchestratorDomainException(
                $"Cannot reactivate decommissioned execution target '{Name}'.");
        if (Status == ExecutionTargetStatus.Active)
            return;

        Status = ExecutionTargetStatus.Active;
        Touch(modifiedByUserId);
        RaiseDomainEvent(new ExecutionTargetActivatedDomainEvent(Id, Name.ToString()));
    }

    public void Decommission(Guid? modifiedByUserId)
    {
        EnsureRegistered();

        if (Status == ExecutionTargetStatus.Decommissioned)
            throw new OrchestratorDomainException(
                $"Execution target '{Name}' is already decommissioned.");

        Status = ExecutionTargetStatus.Decommissioned;
        Touch(modifiedByUserId);
        RaiseDomainEvent(new ExecutionTargetDecommissionedDomainEvent(Id, Name.ToString()));
    }

    /// <summary>
    /// Refuses a hand edit of a generated target, and returns a registered target's origin. The next build would
    /// silently overwrite an edit of a generated target, which is worse than a refusal.
    /// </summary>
    private protected RegisteredOrigin EnsureRegistered() =>
        Registered
        ?? throw new OrchestratorDomainException(
            $"'{Name}' was generated by an environment blueprint and follows what that blueprint builds. "
            + "Change the blueprint, or the environment, rather than the target.");

    // ── Following its blueprint, where one built it ──

    /// <summary>
    /// Points the same target at what a rebuilt level now publishes. It also puts the target back in service if it was
    /// retired with a level that has since been built again.
    /// </summary>
    public void SyncGenerated(ExecutionTargetConnection connection, Guid? modifiedByUserId)
    {
        EnsureGenerated();
        ArgumentNullException.ThrowIfNull(connection);
        EnsureSameType(connection);
        EnsureConnectionComplete(Method, connection);

        if (Connection == connection && Status == ExecutionTargetStatus.Active)
            return;

        Reconnect(connection);
        Status = ExecutionTargetStatus.Active;
        InvalidateVerification();
        Touch(modifiedByUserId);

        RaiseDomainEvent(new ExecutionTargetGeneratedConnectionChangedDomainEvent(Id, Name.ToString()));
        AskForCheck();
    }

    /// <summary>
    /// Records that the target went with the level that built it. The caller removes the row.
    /// </summary>
    public void RemoveGenerated(Guid? modifiedByUserId)
    {
        var generated = EnsureGenerated();

        Touch(modifiedByUserId);
        RaiseDomainEvent(new ExecutionTargetRemovedDomainEvent(
            Id, Name.ToString(), generated.EnvironmentId, generated.SlotName));
    }

    private GeneratedOrigin EnsureGenerated() =>
        Generated ?? throw new OrchestratorDomainException($"'{Name}' was registered, not generated.");

    // ── Checks ──

    /// <remarks>
    /// It asks even while a check is open. Two checks running give the same answer, but a refusal would leave a target
    /// whose check was lost with no way to ask again.
    /// </remarks>
    public void RequestCheck(Guid? modifiedByUserId)
    {
        if (Status == ExecutionTargetStatus.Decommissioned)
        {
            throw new OrchestratorDomainException(
                $"Execution target '{Name}' is decommissioned, so there is nothing to check.");
        }

        Touch(modifiedByUserId);
        AskForCheck();
    }

    /// <summary>
    /// Records what a connection check found. It is an observation, so it is accepted whatever the target's status. It
    /// raises an event only when the answer changes, so the event shows that something broke.
    /// </summary>
    /// <param name="checkId">The check's group execution. Null when no check recorded it.</param>
    public void RecordVerification(
        VerificationStatus status,
        string? message,
        DateTimeOffset checkedAt,
        DateTimeOffset? askedUpTo = null,
        Guid? checkId = null)
    {
        var changed = VerificationStatus != status;

        VerificationStatus = status;
        VerificationMessage = message;
        VerifiedAt = checkedAt;
        CheckRequestedAt = CheckAsks.Answered(CheckRequestedAt, askedUpTo);

        if (!changed)
            return;

        RaiseDomainEvent(new ExecutionTargetVerificationChangedDomainEvent(
            Id, Name.ToString(), status.ToString(), message, checkId));
    }

    /// <summary>
    /// Closes the ask that the check made at <paramref name="upTo"/> was for, once the check ended, with or without an
    /// answer. An ask made since then stays open, and the next check is made from it.
    /// </summary>
    /// <remarks>
    /// So <see cref="CheckRequestedAt"/> is set only while an answer can still come. An ask the ended check could not
    /// answer is not asked again on its own. A person decides whether to retry it (ADR018).
    /// </remarks>
    public void CloseCheckRequests(DateTimeOffset upTo)
    {
        if (!CheckAsks.Close(CheckRequestedAt, upTo, open => CheckRequestedAt = open))
            return;

        Touch(null);
        RaiseDomainEvent(new ExecutionTargetCheckRequestClosedDomainEvent(Id, Name.ToString()));
    }

    // ── Rules ──

    /// <summary><paramref name="connection"/> is already known to be of the target's type.</summary>
    private protected abstract void Reconnect(ExecutionTargetConnection connection);

    /// <summary>A target's type is fixed for its life.</summary>
    private void EnsureSameType(ExecutionTargetConnection connection)
    {
        if (connection.Type != Type)
        {
            throw new OrchestratorDomainException(
                $"'{Name}' is {Article.Before(Type)}, so it cannot be pointed at {Article.Before(connection.Type)}. Register a target of that type "
                + "instead.");
        }
    }

    private static void EnsureMethodFits(ExecutionTargetType type, CredentialMethod method)
    {
        if (!ExecutionTargetTypeRules.Of(type).Allows(method))
            throw new OrchestratorDomainException($"'{method}' is not a way to authenticate to {Article.Before(type)}.");
    }

    /// <summary>The credential types a target can authenticate with, from the one rule that says so.</summary>
    private static IEnumerable<CredentialType> TargetCredentialTypes =>
        Enum.GetValues<CredentialType>().Where(type => CredentialIdentity.TargetMethodFor(type) is not null);

    private static CredentialMethod MethodOf(Credential credential)
    {
        ArgumentNullException.ThrowIfNull(credential);

        return credential.TargetMethod
               ?? throw new OrchestratorDomainException(
                   $"'{credential.Name}' is {Article.Before(credential.Type)} credential, which no target authenticates with. A target "
                   + $"names one of these types: {string.Join(", ", TargetCredentialTypes)}.");
    }

    /// <summary>
    /// A target uses only a credential of its own group, or of a group above it. The credential's owner decides where
    /// its secret goes (ADR018).
    /// </summary>
    private static void EnsureReaches(Credential credential, IReadOnlyCollection<Guid> ownerChain)
    {
        ArgumentNullException.ThrowIfNull(ownerChain);

        if (!ownerChain.Contains(credential.OwnerId))
        {
            throw new OrchestratorDomainException(
                $"'{credential.Name}' belongs to a group that does not reach this target's owner, so the target cannot "
                + "use it. A target uses a credential its own group, or a group above it, owns.");
        }
    }

    /// <summary>
    /// A credential issued in one of a vendor's clouds is not accepted in another, such as a commercial AWS key in
    /// GovCloud. So a target names only a credential of its own cloud (ADR011).
    /// </summary>
    private static void EnsureSameCloud(QualifiedName name, ExecutionTargetConnection connection, string? issuedIn)
    {
        if (issuedIn is not null && issuedIn != connection.CloudName)
        {
            throw new OrchestratorDomainException(
                $"'{name}' is in {connection.CloudName}, and its credential was issued in {issuedIn}: a credential from "
                + "one is not accepted in the other. Name one issued where the target is.");
        }
    }

    /// <summary>
    /// A Cloudflare account's token opens that account and no other. So a target names only its own account's token, or
    /// a user's token, which opens whatever its user may open.
    /// </summary>
    /// <remarks>
    /// Asked when the credential is named. The target's check, which asks Cloudflare, finds a connection moved to
    /// another account later.
    /// </remarks>
    private static void EnsureOwnAccount(QualifiedName name, ExecutionTargetConnection connection, CredentialIdentity identity)
    {
        if (identity is CloudflareApiTokenIdentity { AccountId: { } owner }
            && connection is CloudflareAccountConnection { AccountId: var account }
            && owner != account)
        {
            throw new OrchestratorDomainException(
                $"'{name}' is Cloudflare account {account}, and its token is owned by account {owner}: an account's token "
                + "opens only that account. Name a token this account owns, or a user's token.");
        }
    }

    private static void EnsureExchange(CredentialMethod method)
    {
        if (!CredentialMethodRules.Of(method).IsExchange)
        {
            throw new OrchestratorDomainException(
                $"A generated target stores no credential, so it must be reached by exchange — '{method}' is not.");
        }
    }

    /// <summary>
    /// A generated target's parent is the registered target its level was provisioned into, of the type the exchange is
    /// minted from.
    /// </summary>
    private static void EnsureRegisteredParent(ExecutionTarget parent, CredentialMethod method)
    {
        ArgumentNullException.ThrowIfNull(parent);

        if (CredentialMethodRules.Of(method).ExchangesFrom is { } parentType && parent.Type != parentType)
            throw new OrchestratorDomainException($"'{method}' is reached through {Article.Before(parentType)}, and '{parent.Name}' is {Article.Before(parent.Type)}.");

        if (parent.Registered is null)
        {
            throw new OrchestratorDomainException(
                $"'{parent.Name}' is itself generated. A generated target's parent is the registered target its level "
                + "was provisioned into.");
        }
    }

    private static void EnsureConnectionComplete(CredentialMethod method, ExecutionTargetConnection connection)
    {
        var given = connection.Fields;
        var missing = CredentialMethodRules.Of(method).GeneratedFields.Where(field => !given.ContainsKey(field)).ToList();

        if (missing.Count > 0)
        {
            throw new OrchestratorDomainException(
                $"{Article.CapitalBefore(connection.Type)} reached by {method} needs {string.Join(", ", missing)}.");
        }
    }

    private protected void AskForCheck()
    {
        CheckRequestedAt = DateTimeOffset.UtcNow;
        // Every ask follows the change that made it, which stamped who made it.
        CheckRequestedById = LastModifiedById ?? CreatedById;
        RaiseDomainEvent(new ExecutionTargetCheckRequestedDomainEvent(Id, Name.ToString()));
    }

    /// <summary>A stale Reachable is worse than Unknown, because it is the reading somebody would rely on.</summary>
    private protected void InvalidateVerification()
    {
        VerificationStatus = VerificationStatus.Unknown;
        VerificationMessage = null;
        VerifiedAt = null;
    }

    private void ReplaceCapabilitiesInternal(IEnumerable<string>? capabilities)
    {
        _capabilities.Clear();

        if (capabilities is null)
            return;

        _capabilities.AddRange(capabilities
            .Where(capability => !string.IsNullOrWhiteSpace(capability))
            .Select(capability => capability.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase));
    }
}
