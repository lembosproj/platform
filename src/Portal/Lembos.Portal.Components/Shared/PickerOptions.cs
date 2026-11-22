using Lembos.Orchestrator.GraphQL.Client;

namespace Lembos.Portal.Components.Shared;

/// <summary>A group, as a picker offers it.</summary>
/// <remarks>
/// Its own type rather than the generated result type, so any form can reuse a picker, whichever operation fetched the
/// list. The generated types are per operation, and binding a shared control to one of them would tie every consumer
/// to that query.
/// </remarks>
public sealed record GroupOption(Guid Id, string Name, string? Description);

/// <summary>
/// A person, as a picker offers it.
/// </summary>
/// <remarks>
/// Carries the address as well as the name, because names are not unique and the reader is choosing between people.
/// Two rows that both read "Alex Morgan" are a choice nobody can make correctly. The one fact that separates them is
/// the one that the directory guarantees to be unique.
/// </remarks>
public sealed record UserOption(Guid Id, string Name, string Email);

/// <summary>
/// A role, as a picker offers it.
/// </summary>
/// <param name="PermissionCount">
/// How much it grants. Carried because whoever created a role chose its name, and the name says nothing reliable
/// about breadth. Two rows that read "Reviewer" and "Auditor" give the reader no way to tell which is the larger
/// grant, and that is what the choice is about.
/// </param>
public sealed record RoleOption(Guid Id, string Name, string? Description, int PermissionCount);

/// <summary>A business domain, as a picker offers it.</summary>
public sealed record BusinessDomainOption(Guid Id, string QualifiedName, BusinessDomainType? Type);

/// <summary>A software system, as a picker offers it.</summary>
public sealed record SoftwareSystemOption(Guid Id, string QualifiedName, string? Description);

/// <summary>
/// A blueprint, as a picker offers it.
/// </summary>
/// <param name="Runnable">
/// Whether it has a version that can be run. A blueprint published with no runnable version is permitted but cannot
/// be used. Choosing one creates a component that can never be provisioned. So the picker shows this rather than let
/// the reader find out later.
/// </param>
public sealed record BlueprintOption(Guid Id, string QualifiedName, BlueprintToolType Tool, bool Runnable);
