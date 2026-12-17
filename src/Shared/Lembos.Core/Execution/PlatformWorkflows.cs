namespace Lembos.Core.Execution;

/// <summary>The workflows one service starts and another serves, named once.</summary>
/// <remarks>
/// Constants rather than settings, because both ends of a queue have to agree and they are in different processes. A
/// deployment that changed one end would break the pair without any error. Environments are separated by their own
/// Temporal namespace instead.
/// <para>
/// In Core because the Orchestrator and Identity both name workflows they must never run (ADR007), and neither may
/// reference the Worker.
/// </para>
/// </remarks>
public static class PlatformWorkflows
{
    /// <summary>The queue serving everything that keeps the Orchestrator and Identity in agreement.</summary>
    /// <remarks>
    /// One queue for all of them, because a service account is chosen per queue, and these five workflows act with the
    /// same authority over the same two services.
    /// </remarks>
    public const string IdentitySyncQueue = "identity-sync";

    /// <summary>
    /// The queue for the directory's reads and for the directory arrivals that sign-ins start, served as the Directory
    /// Synchronizer.
    /// </summary>
    public const string DirectorySyncQueue = "directory-sync";

    /// <summary>
    /// The queue for the drift sweep, served as the Drift Reconciler. The sweep asks which placements are due a drift
    /// check, and starts one at each (ADR005). The checks themselves run on each tool's queue, as any work does.
    /// </summary>
    public const string DriftQueue = "drift";

    /// <summary>The queue the workflows and their bookkeeping are served on, whatever tool a group uses.</summary>
    /// <remarks>
    /// Tool-neutral (ADR012). Only the activity that runs the tool is sent to a tool's queue, named by the group's
    /// prepared plan. So the trigger can start a group without knowing which tool its blueprint uses.
    /// </remarks>
    public const string ExecutionQueue = "execution";

    /// <summary>
    /// The queue that notifications are sent from, served by the Worker's notifications module as the Notifier
    /// (ADR019).
    /// </summary>
    public const string NotificationsQueue = "notifications";

    /// <summary>
    /// The queue serving the tool work of a group whose level is a module, applied with Terraform or OpenTofu.
    /// </summary>
    /// <remarks>
    /// Named for what it runs, not for a cloud (ADR007). One fleet serves both module tools, because they read the same
    /// modules, state and providers. It fetches whichever binary the work names, and both share one provider cache.
    /// </remarks>
    public const string ModuleExecutionQueue = "execution-modules";

    /// <summary>
    /// The queue serving the tool work of a group that uses Helm: a chart, a Kubernetes API and a token for it.
    /// </summary>
    public const string HelmExecutionQueue = "execution-helm";

    /// <summary>The queue a connection check is answered on when the module fleet would use what it checks.</summary>
    /// <remarks>
    /// Served by the process that serves <see cref="ModuleExecutionQueue"/>, so a check uses the network and identity
    /// that a tool step would use. It is outside that queue's limit on tool work, so a check never waits for a tool
    /// step to finish (ADR018).
    /// </remarks>
    public const string ModuleCheckQueue = "execution-modules-checks";

    /// <summary>The queue a connection check is answered on when the Helm fleet would use what it checks.</summary>
    public const string HelmCheckQueue = "execution-helm-checks";

    /// <summary>
    /// The id of an instance step group's plan half. There is one per group and attempt, so a repeated start finds the
    /// one already running, and a retry's new attempt starts its own.
    /// </summary>
    public static string InstanceStepGroupPlanWorkflowId(Guid workflowId, int attempt, string groupKey) =>
        $"{workflowId:N}-{attempt}-{groupKey}-plan";

    /// <summary>
    /// The id of an instance step group's apply half, started once its policy step passed. One per group and
    /// attempt.
    /// </summary>
    public static string InstanceStepGroupApplyWorkflowId(Guid workflowId, int attempt, string groupKey) =>
        $"{workflowId:N}-{attempt}-{groupKey}-apply";

    public static string InstanceStepGroupCancelWorkflowId(Guid workflowId, int attempt, string groupKey) =>
        $"{workflowId:N}-{attempt}-{groupKey}-cancel";

    public static string CheckConnectionWorkflowId(Guid workflowId, int attempt) =>
        $"check-connection-{workflowId:N}-{attempt}";

    public static string InspectWorkflowId(Guid workflowId, int attempt) => $"inspect-{workflowId:N}-{attempt}";

    public static string ReadDocumentationWorkflowId(Guid readId) => $"read-documentation-{readId:N}";

    /// <summary>
    /// Makes the provision workflow that builds a newly published environment version: its foundation, then its slots
    /// (ADR012). Handled in the Orchestrator.
    /// </summary>
    public const string ProvisionEnvironmentVersion = "ProvisionEnvironmentVersionWorkflow";

    /// <summary>
    /// Looks at an environment's provisions waiting for their turn and lets the first one go when nothing holds it
    /// back. Then it looks at the releases waiting for the environment to be built. Handled in the Orchestrator.
    /// </summary>
    public const string ProvisionQueue = "ProvisionQueueWorkflow";

    /// <summary>
    /// Makes the release workflow that a newly published resource spec version asks for (ADR015). Handled in the
    /// Orchestrator.
    /// </summary>
    public const string ResourceRelease = "ResourceReleaseWorkflow";

    /// <summary>
    /// Looks at the destinations of running releases along a path, of one component or resource or of all, and passes
    /// what may pass. Handled in the Orchestrator.
    /// </summary>
    public const string ReleaseDestinations = "ReleaseDestinationsWorkflow";

    /// <summary>
    /// Looks at a slot that a placement has left. If a drain holds it, it passes the drain when nothing is deployed
    /// there any more. Handled in the Orchestrator.
    /// </summary>
    public const string SlotEmptied = "SlotEmptiedWorkflow";

    /// <summary>
    /// Makes the connection check that a subject asked for. If a check of it is still running, the request waits for
    /// that check to end. Handled in the Orchestrator.
    /// </summary>
    public const string StartConnectionCheck = "StartConnectionCheckWorkflow";

    /// <summary>
    /// Runs one attempt of a connection check: each of its step groups on the fleet that would do the real work, with
    /// each step's answer recorded on the subject and on the step (ADR018).
    /// </summary>
    /// <remarks>
    /// A check that finds a subject unreachable has still answered, so the workflow ends successfully either way.
    /// </remarks>
    public const string CheckConnection = "CheckConnectionWorkflow";

    /// <summary>
    /// Makes the inspect that a draft level's reading was asked for, by a check that found its artifact or by an
    /// import. One at a time per level. Handled in the Orchestrator (ADR018).
    /// </summary>
    public const string StartInspect = "StartInspectWorkflow";

    /// <summary>
    /// Runs one attempt of an inspect: fetches the level's source on the fleet that would run it, reads what it
    /// declares, and records it in batches, the last of which imports it where an author asked (ADR018).
    /// </summary>
    public const string Inspect = "InspectWorkflow";

    /// <summary>
    /// Starts the read of an entity's documentation that was asked for, when no other read of it runs. Handled in the
    /// Orchestrator.
    /// </summary>
    public const string StartDocumentationRead = "StartDocumentationReadWorkflow";

    /// <summary>
    /// Runs one read of an entity's documentation: checks its folder out at the ref, through source access, and sends
    /// the pages and images to the Orchestrator, which keeps them as the documentation's snapshot.
    /// </summary>
    public const string ReadDocumentation = "ReadDocumentationWorkflow";

    /// <summary>
    /// Runs the plan half of one instance step group: works out the configuration, prepares the workspace, plans, and
    /// asks for the on-plan policy verdicts. The tool's work is sent to the fleet that has the tool (ADR012).
    /// </summary>
    public const string InstanceStepGroupPlan = "InstanceStepGroupPlanWorkflow";

    /// <summary>
    /// Runs the apply half of one instance step group once its policy step passed: plans again, checks the plan is the
    /// one that was approved, applies it, and reads what the instance published. The tool's work is sent to the fleet
    /// that has the tool (ADR012).
    /// </summary>
    public const string InstanceStepGroupApply = "InstanceStepGroupApplyWorkflow";

    /// <summary>
    /// Stops an instance step group that a person cancelled while a step ran: cancels its plan or apply half, waits for
    /// the tool to stop, and records the group as cancelled if nothing else did.
    /// </summary>
    public const string InstanceStepGroupCancel = "InstanceStepGroupCancelWorkflow";

    /// <summary>
    /// Decides what a workflow's attempt does next once one of its groups ended. It ends the attempt when its last
    /// group has ended. Handled in the Orchestrator.
    /// </summary>
    public const string WorkflowProgress = "WorkflowProgressWorkflow";

    /// <summary>
    /// Ends a teardown step group's grace period when it is over, which starts the group's plan half. Sent when the
    /// group is reached, to run when the grace period ends. Handled in the Orchestrator.
    /// </summary>
    public const string PassGrace = "PassGraceWorkflow";

    /// <summary>
    /// Looks at a drain's slot, and passes the drain once nothing is deployed there. Sent when the drain is reached.
    /// Handled in the Orchestrator.
    /// </summary>
    public const string PassEmpty = "PassEmptyWorkflow";

    /// <summary>
    /// Tells the owners of what is still deployed in a drained slot that its deadline has passed. Sent when the slot
    /// drains, to run when its deadline passes. Handled in the Orchestrator.
    /// </summary>
    public const string DrainOverdue = "DrainOverdueWorkflow";


    /// <summary>
    /// Puts what one subject's events tell people in their inboxes: whom each concerns, and which questions an answer
    /// closed (ADR019). Handled in the Orchestrator, one subject at a time, in the order the events happened.
    /// </summary>
    public const string Notify = "NotifyWorkflow";

    /// <summary>Sends one notification owed to one destination, and records the result (ADR019).</summary>
    public const string DeliverNotification = "DeliverNotificationWorkflow";

    /// <summary>Sends a destination waiting to be connected the code that proves it answers.</summary>
    public const string ConnectNotificationDestination = "ConnectNotificationDestinationWorkflow";

    /// <summary>Edits a posted notification to say how its question was answered (ADR019).</summary>
    public const string SettleNotificationDelivery = "SettleNotificationDeliveryWorkflow";

    /// <summary>
    /// Edits a posted connection code to say it connected its destination, or that a newer one replaced it.
    /// </summary>
    public const string SettleNotificationDestinationCode = "SettleNotificationDestinationCodeWorkflow";

    /// <summary>
    /// Renders what one subject's events tell the platform's webhooks, and owes its event to each webhook that wants
    /// one (ADR020). Handled in the Orchestrator, one subject at a time, in the order the events happened.
    /// </summary>
    public const string PublishWebhookEvents = "PublishWebhookEventsWorkflow";

    /// <summary>
    /// Signs and sends one event owed to one webhook, and records what its endpoint answered (ADR020).
    /// </summary>
    public const string DeliverWebhook = "DeliverWebhookWorkflow";

    /// <summary>
    /// Sends a webhook its signed test event, which connects the webhook once its endpoint accepts it (ADR020).
    /// </summary>
    public const string VerifyWebhook = "VerifyWebhookWorkflow";

    /// <summary>Creates the Identity account for an invited user and sends the invitation.</summary>
    public const string UserProvisioning = "UserProvisioningWorkflow";

    /// <summary>Makes a person's account match the Orchestrator's record of them: profile, status, claims.</summary>
    public const string UserIdentitySync = "UserIdentitySyncWorkflow";

    /// <summary>Carries a role's permission set to the claims Identity issues for it.</summary>
    public const string RolePermissionsSync = "RolePermissionsSyncWorkflow";

    /// <summary>Tells the Orchestrator that an invited person has signed in for the first time.</summary>
    public const string UserActivation = "UserActivationWorkflow";

    /// <summary>
    /// Sends one message that Identity owes — an invitation, a confirmation, a password reset — and forgets it.
    /// </summary>
    public const string SendAccountMail = "SendAccountMailWorkflow";

    /// <summary>
    /// Records a directory member who arrived at sign-in, and has the directory read for their roles (ADR010).
    /// </summary>
    public const string DirectoryArrival = "DirectoryArrivalWorkflow";

    /// <summary>
    /// Makes a team's machine account exist in Identity as the Orchestrator holds it: client, credential,
    /// status, claims.
    /// </summary>
    public const string ServiceAccountIdentitySync = "ServiceAccountIdentitySyncWorkflow";
}

public sealed record ProvisionEnvironmentVersionRequest(Guid EnvironmentId, Guid VersionId);

public sealed record ProvisionQueueRequest(Guid EnvironmentId);

public sealed record ResourceReleaseRequest(Guid ResourceId, Guid SpecVersionId);

/// <summary>
/// Look at the destinations of one component's or resource's running releases, or of every one where both are null.
/// </summary>
/// <param name="SubjectType">The subject's type, <c>component</c> or <c>resource</c>.</param>
public sealed record ReleaseDestinationsRequest(string? SubjectType, Guid? SubjectId);

/// <summary>
/// A placement has left a slot. Tear the slot down if its teardown waits for it to be empty and it is.
/// </summary>
public sealed record SlotEmptiedRequest(Guid EnvironmentId, string SlotName);

/// <summary>What a connection check is about.</summary>
public enum ConnectionCheckSubject
{
    /// <summary>An execution target: can its credential reach what its connection names?</summary>
    ExecutionTarget = 1,

    /// <summary>A blueprint version: can its artifact, and its slot level's if it has one, be fetched?</summary>
    BlueprintVersion = 2,

    /// <summary>A credential: is it accepted wherever it is used?</summary>
    Credential = 3
}

/// <param name="SubjectId">The target, the blueprint version, or the credential.</param>
/// <remarks>
/// Only an id, so a check made after a second edit lays out what exists now, not what existed when it was asked for.
/// Every other trigger carries only an id for the same reason.
/// </remarks>
public sealed record StartConnectionCheckRequest(ConnectionCheckSubject Subject, Guid SubjectId);

public sealed record CheckConnectionRequest(Guid WorkflowId, int Attempt);

/// <remarks>Only an id, as with a check's start, so it lays out what exists when it is made.</remarks>
public sealed record StartInspectRequest(Guid SourceInterfaceId);

public sealed record InspectRequest(Guid WorkflowId, int Attempt);

/// <remarks>Only an id, as with a check's start, so it reads the source set when it is made.</remarks>
public sealed record StartDocumentationReadRequest(Guid DocumentationId);

/// <param name="ReadId">The read the Orchestrator started. Anything recorded for another read is dropped.</param>
public sealed record ReadDocumentationRequest(Guid DocumentationId, Guid ReadId);

/// <summary>
/// Run one half of one instance step group, or stop it. The group's steps are read from its workflow.
/// </summary>
public sealed record InstanceStepGroupRequest(Guid WorkflowId, int Attempt, Guid GroupExecutionId);

/// <param name="ReleasedType">
/// For a release along a path, its subject's type, <c>component</c> or <c>resource</c>. The destinations of the
/// subject's other releases are looked at too.
/// </param>
/// <param name="ReleasedId">For a release along a path, its subject.</param>
public sealed record WorkflowProgressRequest(Guid WorkflowId, int Attempt, string? ReleasedType = null, Guid? ReleasedId = null);

public sealed record PassGraceRequest(Guid GroupExecutionId);

public sealed record PassEmptyRequest(Guid GroupExecutionId);

public sealed record DrainOverdueRequest(Guid SlotInstanceId, DateTimeOffset Deadline);


public sealed record DeliverNotificationRequest(Guid DeliveryId);

public sealed record ConnectNotificationDestinationRequest(Guid DestinationId);

public sealed record SettleNotificationDeliveryRequest(Guid DeliveryId);

/// <param name="OwnerType">
/// A <c>DestinationOwner</c>: <c>Person</c> or <c>Group</c>. The edited post's wording depends on it.
/// </param>
/// <param name="Channel">A <c>NotificationChannel</c>: <c>Slack</c> or <c>Teams</c>, whose post it is.</param>
/// <param name="Connected">True when the code connected it; false when a newer code replaced it.</param>
public sealed record SettleNotificationDestinationCodeRequest(
    Guid DestinationId,
    string OwnerType,
    string Channel,
    string PostedIn,
    string PostedAs,
    bool Connected);

/// <remarks>The delivery holds the body and the webhook its address, both read as it is sent.</remarks>
public sealed record DeliverWebhookRequest(Guid DeliveryId);

/// <summary>Send a webhook its test event, to wherever it posts when the test is sent.</summary>
public sealed record VerifyWebhookRequest(Guid WebhookId);


/// <param name="UserId">The Orchestrator's user. The account adopts this id (ADR007).</param>
public sealed record UserProvisioningRequest(Guid UserId);

/// <remarks>
/// An id, not a diff, so the order of runs does not matter. The workflow reads what is true now and pushes that, so two
/// runs at the same time cannot leave Identity with a stale name.
/// </remarks>
public sealed record UserIdentitySyncRequest(Guid UserId);

/// <param name="RoleId">
/// The workflow, not the trigger, finds the role's holders, so it syncs the people who hold the role at dispatch.
/// </param>
public sealed record RolePermissionsSyncRequest(Guid RoleId);

/// <param name="AccountId">
/// The Identity account, which is also the Orchestrator's user id — one principal, one identifier.
/// </param>
public sealed record UserActivationRequest(Guid AccountId);

/// <param name="AccountId">The account Identity created, whose id the Orchestrator adopts (ADR007).</param>
/// <param name="Name">What the sign-in called them, until the directory says otherwise.</param>
/// <param name="Email">Their address as the sign-in gave it, until the directory says otherwise.</param>
/// <remarks>
/// It carries the person, not only the id, because what the sign-in said is the only record of them until the
/// directory is read, and a workflow has nowhere in Identity to read it back from.
/// </remarks>
public sealed record DirectoryArrivalRequest(Guid AccountId, string Name, string Email);

/// <param name="MailId">
/// Never the message, because its link is a credential and a workflow's arguments are kept in its history.
/// </param>
public sealed record AccountMailRequest(Guid MailId);

/// <param name="ServiceAccountId">An id, not a diff, as with <see cref="UserIdentitySyncRequest"/>.</param>
/// <remarks>
/// Never the credential, because anybody who reads the trigger table can read a trigger row. The sync reads the secret
/// from the Orchestrator at dispatch, once, under an internal permission.
/// </remarks>
public sealed record ServiceAccountIdentitySyncRequest(Guid ServiceAccountId);
