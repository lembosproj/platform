namespace Lembos.Orchestrator.Domain.SeedWork;

/// <summary>
/// Non-generic view of <see cref="AuditableEntity{TCreator}"/>'s actor fields, so infrastructure can match any
/// auditable entity. Generic classes are not covariant in C#, so a pattern against
/// <c>AuditableEntity&lt;Entity&gt;</c> never matches an <c>AuditableEntity&lt;User&gt;</c>.
/// </summary>
public interface IAuditableEntity
{
    Guid? CreatedById { get; }
    Guid? LastModifiedById { get; }

    /// <summary>The version a watching page is told about, and the one it compares its own read against.</summary>
    long ConcurrencyToken { get; }
}
