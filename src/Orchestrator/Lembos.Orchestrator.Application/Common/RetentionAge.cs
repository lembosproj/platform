using Lembos.Orchestrator.Domain.Aggregates;

namespace Lembos.Orchestrator.Application.Common;

/// <summary>
/// An age past which something is removed, as the deployment configured it. Zero keeps everything.
/// </summary>
/// <remarks>
/// It is a base, not one type. A transcript's age (ADR013) and an audit entry's age (ADR003) are two settings, each its
/// own singleton, and a handler takes the one it applies. Either way the Orchestrator owns the age, so a caller that
/// asks for a sweep cannot shorten it.
/// </remarks>
public abstract record RetentionAge(TimeSpan KeptFor)
{
    public bool IsEnabled => KeptFor > TimeSpan.Zero;

    /// <summary>The instant <paramref name="now"/> minus the age. Null when everything is kept.</summary>
    public DateTimeOffset? CutoffAt(DateTimeOffset now) => IsEnabled ? Retention.Cutoff(KeptFor, now) : null;
}
