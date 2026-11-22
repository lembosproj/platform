using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;

/// <summary>
/// How a target came to be: registered by somebody, or built by an environment blueprint (see ADR011).
/// </summary>
public abstract record TargetOrigin
{
    private protected TargetOrigin() { }
}

/// <summary>Somebody registered it, naming a credential. It holds no secret.</summary>
/// <param name="CredentialId">
/// The credential it authenticates with, owned by the target owner's group or a group above it.
/// </param>
/// <param name="CredentialCloud">
/// The cloud the credential was issued in, such as an AWS partition, or null for a vendor with a single cloud. A
/// credential's cloud never changes once issued, so it is kept here for the rule that a target names only a credential
/// of its own cloud.
/// </param>
public sealed record RegisteredOrigin(Guid CredentialId, string? CredentialCloud) : TargetOrigin;

/// <summary>
/// An environment blueprint built it. It is reached by exchanging the credential of <paramref name="Parent"/>, and it
/// stores no credential of its own.
/// </summary>
/// <param name="Parent">The registered target its level was built in: the account its cluster was built in.</param>
/// <param name="GeneratedBy">
/// What built it: the environment, for a target its environment blueprint generated, or the resource or component whose
/// realisation did.
/// </param>
/// <param name="SlotName">
/// The slot a slot-level target was generated for. Null for a target generated at the foundation, which every slot
/// shares.
/// </param>
public sealed record GeneratedOrigin(EntityRef Parent, EntityRef GeneratedBy, Guid EnvironmentId, string? SlotName)
    : TargetOrigin;
