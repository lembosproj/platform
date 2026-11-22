using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;

/// <summary>
/// That the credential reads the platform's directory, the roster its people are provisioned from, and how the last
/// read went (ADR010, ADR018).
/// </summary>
public class CredentialDirectoryUse : Entity
{
    // ── Verification: what the last read found ──

    public VerificationStatus VerificationStatus { get; private set; }

    /// <summary>When it was last read, whatever it found.</summary>
    public DateTimeOffset? VerifiedAt { get; private set; }

    public string? VerificationMessage { get; private set; }

    /// <summary>When it was last read whole — what "the directory has not been read since" counts from.</summary>
    public DateTimeOffset? LastReadAt { get; private set; }

    /// <summary>How many people the last whole read listed.</summary>
    public int? RosterSize { get; private set; }

    public DateTimeOffset? CheckRequestedAt { get; private set; }

    public bool IsCheckPending => CheckRequestedAt is not null;

    // EF Core
    protected CredentialDirectoryUse() { }

    internal CredentialDirectoryUse(DateTimeOffset requestedAt)
    {
        Id = Guid.CreateVersion7();
        VerificationStatus = VerificationStatus.Unknown;
        CheckRequestedAt = requestedAt;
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
    }

    /// <returns>Whether the answer changed — the only time it is announced.</returns>
    internal bool Record(VerificationStatus status, string? message, int? rosterSize, DateTimeOffset readAt, DateTimeOffset? askedUpTo)
    {
        var changed = VerificationStatus != status;

        VerificationStatus = status;
        VerificationMessage = message;
        VerifiedAt = readAt;
        CheckRequestedAt = CheckAsks.Answered(CheckRequestedAt, askedUpTo);

        if (status == VerificationStatus.Reachable)
        {
            LastReadAt = readAt;
            RosterSize = rosterSize ?? RosterSize;
        }

        return changed;
    }
}
