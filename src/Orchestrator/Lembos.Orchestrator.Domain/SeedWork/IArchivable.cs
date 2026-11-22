namespace Lembos.Orchestrator.Domain.SeedWork;

/// <summary>
/// An aggregate that can be taken out of its active population and put back — archived and restored — and
/// says which it is.
/// </summary>
/// <remarks>
/// What archiving means differs by type, so each aggregate keeps the fact in its own status (ADR003). The activity map
/// (ADR013) reads this before and after a commit to say <c>archived</c> or <c>restored</c>.
/// </remarks>
public interface IArchivable
{
    bool IsArchived { get; }
}
