using Lembos.Orchestrator.GraphQL.Client;

namespace Lembos.Portal.Components.Shared.Versions;

/// <summary>One version a draft may be started from, as the new-version sheet offers it.</summary>
/// <param name="Status">
/// Its status, shown beside the tag rather than used to filter the list. An author may reasonably choose to revive a
/// withdrawn version or to branch from a colleague's draft. A page should not make that choice for them without being
/// asked. So every version is offered, and the author chooses knowing what each one is.
/// </param>
public sealed record VersionSeed(Guid VersionId, string Tag, VersionStatus Status);
