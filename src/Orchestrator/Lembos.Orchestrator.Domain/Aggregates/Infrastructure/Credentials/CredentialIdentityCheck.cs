using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;

/// <summary>Whether the system that issued a credential still accepts it, and as whom (ADR018).</summary>
/// <remarks>
/// A use's check can fail for reasons that are not the credential's. This one answers only about the credential, so a
/// revoked token shows as revoked on its own page before any use fails. It is a row of its own, so recording an answer
/// never touches the row that its owners edit.
/// </remarks>
public class CredentialIdentityCheck : Entity
{
    public VerificationStatus VerificationStatus { get; private set; }

    public DateTimeOffset? VerifiedAt { get; private set; }

    public string? VerificationMessage { get; private set; }

    /// <summary>Who its issuer says it is (a login, an ARN, a service account); null unless it was accepted.</summary>
    public string? AuthenticatedAs { get; private set; }

    /// <summary>When its issuer stops accepting it, where the issuer says; kept only with an acceptance.</summary>
    public DateTimeOffset? ExpiresAt { get; private set; }

    public DateTimeOffset? CheckRequestedAt { get; private set; }

    public bool IsCheckPending => CheckRequestedAt is not null;

    // EF Core
    protected CredentialIdentityCheck() { }

    /// <summary>Not asked yet: its credential asks once it is made, when there is anybody to ask.</summary>
    internal CredentialIdentityCheck(Guid id)
    {
        Id = id;
        VerificationStatus = VerificationStatus.Unknown;
    }

    internal void AskForCheck(DateTimeOffset at) => CheckRequestedAt = at;

    /// <summary>Closes the ask a check made at <paramref name="upTo"/> was for, answered or not (ADR018).</summary>
    /// <returns>Whether an ask was open and is now closed.</returns>
    internal bool CloseCheckRequest(DateTimeOffset upTo) => CheckAsks.Close(CheckRequestedAt, upTo, open => CheckRequestedAt = open);

    /// <summary>A stale accepted is worse than Unknown: it is the answer somebody would rely on.</summary>
    internal void Invalidate()
    {
        VerificationStatus = VerificationStatus.Unknown;
        VerificationMessage = null;
        VerifiedAt = null;
        AuthenticatedAs = null;
        ExpiresAt = null;
    }

    /// <returns>Whether the answer changed — the only time it is announced.</returns>
    internal bool Record(
        VerificationStatus status,
        string? message,
        string? authenticatedAs,
        DateTimeOffset? expiresAt,
        DateTimeOffset checkedAt,
        DateTimeOffset? askedUpTo)
    {
        var changed = VerificationStatus != status;

        VerificationStatus = status;
        VerificationMessage = message;
        VerifiedAt = checkedAt;
        AuthenticatedAs = status == VerificationStatus.Reachable ? authenticatedAs : null;
        ExpiresAt = status == VerificationStatus.Reachable ? expiresAt : null;
        CheckRequestedAt = CheckAsks.Answered(CheckRequestedAt, askedUpTo);

        return changed;
    }
}
