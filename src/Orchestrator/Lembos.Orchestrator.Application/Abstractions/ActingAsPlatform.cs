using Lembos.Core.Authorization;

namespace Lembos.Orchestrator.Application.Abstractions;

/// <summary>
/// Marks a scope as the platform acting on its own behalf — a decision this service takes because something it
/// owns finished, rather than because somebody asked.
/// </summary>
/// <remarks>
/// An in-process trigger handler turns it on before it sends a command. The <see cref="ICurrentPrincipal"/>
/// registration reads it and then answers with <see cref="PlatformActor"/> instead of the HTTP caller, which is absent.
/// It is scoped, so it can be on only in a scope that a handler opened.
/// </remarks>
public sealed class ActingAsPlatform
{
    public bool IsOn { get; private set; }

    public void TurnOn() => IsOn = true;
}

/// <summary>
/// The platform principal, holding only what the Orchestrator's own follow-up decisions need.
/// </summary>
/// <remarks>
/// It deliberately does not hold every permission. The platform principal has unbounded reach, because it authors the
/// platform's own writes. So the permission set is what limits it here. It holds only what these actions need, and the
/// reads they need: triggering the release that a published version asks for, moving a release along the path that its
/// versions declared, asking for the provision that is due when a torn-down slot is asked to be built again, delivering
/// what its events tell people (ADR019), publishing what a group's webhooks are owed (ADR020), answering a step's tool
/// for the state that the step was given access to (ADR012), and starting the checks that subjects ask for and ending
/// their attempts. A handler that needs more has to add it here, where a reviewer sees it.
/// </remarks>
public sealed class PlatformActor : ICurrentPrincipal
{
    public static readonly PlatformActor Instance = new();

    public Guid? PrincipalId => PlatformPrincipal.Id;

    public IReadOnlyCollection<Permission> Permissions { get; } =
    [
        Permission.DeliveryReleasesRead,
        Permission.DeliveryReleasesWrite,
        Permission.DeliveryReleasesPromote,
        Permission.AutomationWorkflowsWrite,
        Permission.OrganizationNotificationsDeliver,
        Permission.Internal.Webhooks.Publish,
        // Terraform's backend reaching the state the platform keeps for a group, each request checked against the
        // access that group was handed (ADR012).
        Permission.Internal.Execution.State,
        // Starting the connection check a subject asked for, and ending an attempt once its last group has (ADR012).
        Permission.Internal.Execution.Workflows
    ];

    public Guid? ActorId => null;
}
