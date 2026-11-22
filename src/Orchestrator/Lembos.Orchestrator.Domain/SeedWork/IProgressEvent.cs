namespace Lembos.Orchestrator.Domain.SeedWork;

/// <summary>
/// An event that records a machine's progress through work somebody already asked for, such as a step that started
/// or finished. It is never written as an audit entry (ADR003).
/// </summary>
public interface IProgressEvent : IDomainEvent;
