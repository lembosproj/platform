namespace Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;

/// <summary>
/// Where a notification opens, as the ids the Portal turns into an address: the page its decision or its fix is made
/// on, rather than the entity that raised it.
/// </summary>
/// <remarks>
/// A workflow has no page of its own, so the page is its subject's, with the group execution, release or workflow to
/// open there. Ids rather than a path, so the Orchestrator never writes the Portal's routes.
/// </remarks>
/// <param name="Type">
/// The entity type of the page: <c>component</c>, <c>resource</c>, <c>environment</c>, <c>execution-target</c>,
/// <c>credential</c> or <c>blueprint</c>.
/// </param>
/// <param name="Name">
/// Its name when the notification was raised, so a page that no longer exists still says what it was.
/// </param>
/// <param name="Slot">
/// On an environment, the slot the work acts on; on a component or a resource with no workflow to open, the slot it is
/// placed in, which opens where its placements are listed.
/// </param>
/// <param name="Version">
/// On a versioned page, the version to open — a blueprint's version that cannot be fetched.
/// </param>
/// <param name="GroupExecutionId">The group execution to open on the page: a release's deploy, say.</param>
/// <param name="ReleaseId">The release workflow the group execution is of.</param>
/// <param name="WorkflowId">The workflow to open on the page.</param>
public sealed record NotificationPage(
    string Type,
    Guid Id,
    string? Name = null,
    string? Slot = null,
    Guid? GroupExecutionId = null,
    Guid? ReleaseId = null,
    string? Version = null,
    Guid? WorkflowId = null);
