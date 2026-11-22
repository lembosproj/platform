using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Abstractions;

/// <summary>
/// Names for an ownership refusal: who was refused, and what they were refused.
/// </summary>
/// <remarks>
/// These names are read only when a request is being refused. Reach is checked on every write, but a name is needed
/// only in the message that refuses. Resolving names up front would put two reads on every mutation, for an answer that
/// nearly none of them need. A reference to a component or a resource is named by its qualified name, because the
/// refused person recognises that. They do not recognise "resource:" and an id.
/// </remarks>
public interface IRefusalNames
{
    /// <summary>A person's or a machine's name, or null when the principal no longer exists.</summary>
    ValueTask<string?> PrincipalAsync(Guid principalId, CancellationToken cancellationToken = default);

    /// <summary>The qualified name of what a reference points at, or null for a type this cannot name.</summary>
    ValueTask<string?> EntityAsync(EntityRef reference, CancellationToken cancellationToken = default);
}
