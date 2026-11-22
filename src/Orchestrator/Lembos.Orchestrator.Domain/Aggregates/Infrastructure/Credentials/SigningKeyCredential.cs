using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;

/// <summary>
/// A key the platform generated to sign what it sends one group's webhook (Standard Webhooks), shown to its owner once.
/// </summary>
/// <remarks>No issuer can be asked about it. The endpoint accepting its signed test event proves it (ADR020).</remarks>
public sealed class SigningKeyCredential : Credential
{
    /// <summary>How long a rotated key keeps being signed with beside the new one.</summary>
    public static readonly TimeSpan Overlap = TimeSpan.FromDays(1);

    // Its identity has no fields, so there is nothing to store and every one is the same.
    private static readonly SigningKeyIdentity Fieldless = new();

    // EF Core
    private SigningKeyCredential() { }

    internal SigningKeyCredential(Basics basics) : base(basics, Fieldless) { }

    public override SigningKeyIdentity Identity => Fieldless;

    /// <summary>A key Lembos generated, owned by the group whose webhook it signs for.</summary>
    public static SigningKeyCredential Generate(
        QualifiedName name,
        ProtectedSecret key,
        Guid ownerId,
        string? description,
        Guid? createdById) =>
        (SigningKeyCredential)Register(name, Fieldless, key, ownerId, description, createdById);

    public override bool CanBeChecked => false;

    /// <summary>
    /// The key before the one in force, signed with beside it until its time is up. Null before the first rotation.
    /// After its time is up it stays, and <see cref="RetiringKey.SignsAt"/> is false.
    /// </summary>
    public RetiringKey? Retiring { get; private set; }

    /// <summary>Replaces the key, and keeps signing with the one before it for <see cref="Overlap"/>.</summary>
    public void Rotate(ProtectedSecret secret, DateTimeOffset at, Guid? modifiedByUserId)
    {
        EnsureManagedHere();
        ArgumentNullException.ThrowIfNull(secret);

        Retiring = StoredSecret is { } previous ? new RetiringKey(previous, at + Overlap) : null;
        StoredSecret = secret;
        Touch(modifiedByUserId);

        RaiseDomainEvent(new CredentialRotatedDomainEvent(Id, Name.ToString()));
    }

    private protected override void Reidentify(CredentialIdentity identity) { }
}

/// <summary>A signing key's previous key, and until when it is signed with beside the new one.</summary>
public sealed record RetiringKey
{
    public RetiringKey(ProtectedSecret secret, DateTimeOffset until)
    {
        ArgumentNullException.ThrowIfNull(secret);
        Secret = secret;
        Until = until;
    }

    // EF Core
    private RetiringKey() => Secret = null!;

    public ProtectedSecret Secret { get; }

    public DateTimeOffset Until { get; }

    /// <summary>Whether it is still signed with at <paramref name="now"/>.</summary>
    public bool SignsAt(DateTimeOffset now) => Until > now;
}
