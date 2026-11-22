namespace Lembos.Orchestrator.Domain.SeedWork;

/// <summary>
/// An entity whose human-facing identity is a <see cref="QualifiedName"/>, so persistence can map that name once for
/// every aggregate that has one.
/// </summary>
public interface IHasQualifiedName
{
    QualifiedName Name { get; }
}
