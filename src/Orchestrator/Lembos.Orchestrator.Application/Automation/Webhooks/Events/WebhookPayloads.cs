using System.ComponentModel;

namespace Lembos.Orchestrator.Application.Automation.Webhooks.Events;

// What each event in the catalog carries as its CloudEvents data (ADR020). Versioned by name: a field added that a
// receiver may ignore keeps the version, and anything else is a new record and a new schema beside the old one, so a
// receiver written against v1 keeps working. Each is exported as JSON Schema to contracts/events/.

// ── Shared ──

[Description("The group that owns what the event is about.")]
public sealed record WebhookGroupV1(Guid Id, string Name);

[Description("Something the event names: its entity type, its id, and what it was called when the event happened.")]
public sealed record WebhookEntityV1(
    [property: Description("The entity type, in the platform's kebab-case: component, resource, environment, release, execution-target, credential, blueprint, webhook.")]
    string Type,
    Guid Id,
    string Name);

// ── Workflow groups ──

[Description("A group waits for the people policy asks for to approve it: an instance step group's plan before it is applied, or a release going into an environment.")]
public sealed record GroupAwaitingApprovalV1(
    Guid WorkflowId,
    [property: Description("The attempt of the workflow, starting at 1; a retry is the next.")] int Attempt,
    Guid GroupExecutionId,
    [property: Description("The group's key within its workflow, such as slot-eu-1, or enter-prod for a release going into an environment.")] string Group,
    [property: Description("What the workflow does: Provision.")] string WorkflowType,
    [property: Description("What the workflow acts on: a component, a resource, or an environment.")] WebhookEntityV1 Subject,
    WebhookEntityV1 Environment,
    [property: Description("The slot it works in; null for a release going into an environment.")] string? Slot,
    [property: Description("How many approvals it asks for, across its requirements.")] int ApprovalsAsked,
    WebhookGroupV1 Owner,
    [property: Description("The workflow in the Portal.")] string Link);

[Description("Everyone a group's policy asked to agree did: an instance step group's plan is applied next, or a release goes into the environment.")]
public sealed record GroupApprovedV1(
    Guid WorkflowId,
    int Attempt,
    Guid GroupExecutionId,
    string Group,
    string WorkflowType,
    WebhookEntityV1 Subject,
    WebhookEntityV1 Environment,
    [property: Description("The slot it works in; null for a release going into an environment.")] string? Slot,
    [property: Description("How many approvals it was given.")] int Approvals,
    WebhookGroupV1 Owner,
    string Link);

[Description("A person said no where a group's policy asked them to agree: nothing an instance step group planned is applied, or a release does not go into the environment.")]
public sealed record GroupRejectedV1(
    Guid WorkflowId,
    int Attempt,
    Guid GroupExecutionId,
    string Group,
    string WorkflowType,
    WebhookEntityV1 Subject,
    WebhookEntityV1 Environment,
    [property: Description("The slot it works in; null for a release going into an environment.")] string? Slot,
    string Reason,
    WebhookGroupV1 Owner,
    string Link);

[Description("An instance step group started: it works out its configuration and plans.")]
public sealed record GroupStartedV1(
    Guid WorkflowId,
    int Attempt,
    Guid GroupExecutionId,
    string Group,
    string WorkflowType,
    WebhookEntityV1 Subject,
    WebhookEntityV1 Environment,
    string Slot,
    WebhookGroupV1 Owner,
    string Link);

[Description("An instance step group finished, and what it planned is in place.")]
public sealed record GroupSucceededV1(
    Guid WorkflowId,
    int Attempt,
    Guid GroupExecutionId,
    string Group,
    string WorkflowType,
    WebhookEntityV1 Subject,
    WebhookEntityV1 Environment,
    string Slot,
    WebhookGroupV1 Owner,
    string Link);

[Description("An instance step group failed: one of its steps could not do its work. Or a release could not go into an environment: policy blocked it, its build is quarantined, or what it reads cannot be read there.")]
public sealed record GroupFailedV1(
    Guid WorkflowId,
    int Attempt,
    Guid GroupExecutionId,
    string Group,
    string WorkflowType,
    WebhookEntityV1 Subject,
    WebhookEntityV1 Environment,
    [property: Description("The slot it works in; null for a release going into an environment.")] string? Slot,
    [property: Description("Why, as the failed step recorded it.")] string Reason,
    WebhookGroupV1 Owner,
    string Link);

[Description("A person stopped an instance step group, and nothing of it is left running.")]
public sealed record GroupCancelledV1(
    Guid WorkflowId,
    int Attempt,
    Guid GroupExecutionId,
    string Group,
    string WorkflowType,
    WebhookEntityV1 Subject,
    WebhookEntityV1 Environment,
    string Slot,
    string? Reason,
    WebhookGroupV1 Owner,
    string Link);

// ── Checks ──

[Description("A check found something the platform depends on not working: a target unreachable, a credential refused, a blueprint version that cannot be fetched.")]
public sealed record CheckFailedV1(
    [property: Description("What was checked: an execution-target, a credential or a blueprint.")] WebhookEntityV1 Subject,
    [property: Description("Which check: Connection for a target, Availability for a blueprint version, and for a credential the use it was checked for — Identity, SourceAccess, Directory.")] string Check,
    [property: Description("Which part of it: a credential's source type, a blueprint's version tag.")] string? Scope,
    [property: Description("What the check found: Unauthorized, Unreachable or Misconfigured — and for a blueprint version also NotFound, DigestMismatch or Error.")] string Status,
    string? Message,
    WebhookGroupV1 Owner,
    [property: Description("Where it is put right, in the Portal.")] string Link);

[Description("A check that had failed passes again.")]
public sealed record CheckRecoveredV1(
    WebhookEntityV1 Subject,
    string Check,
    string? Scope,
    WebhookGroupV1 Owner,
    string Link);

// ── Instances ──

[Description("A drift check found what stands at a component's or a resource's instance changed outside Lembos — by hand against the cloud or the cluster — or other drift than the check before it found. The same drift found again is not sent again.")]
public sealed record InstanceDriftedV1(
    [property: Description("The instance: a component's or a resource's placement in a slot.")] Guid InstanceId,
    [property: Description("The component or resource placed there.")] WebhookEntityV1 Subject,
    WebhookEntityV1 Environment,
    string Slot,
    [property: Description("How many resources or objects it found changed, deleted, extra or no longer in the state.")] int Count,
    [property: Description("The drift check that found it.")] Guid CheckWorkflowId,
    WebhookGroupV1 Owner,
    [property: Description("The drift check in the Portal, with what it found.")] string Link);

[Description("What had drifted at a component's or a resource's instance no longer has: a drift check found nothing changed outside Lembos, or a deployment applied what its tool builds over what had changed.")]
public sealed record InstanceDriftResolvedV1(
    Guid InstanceId,
    WebhookEntityV1 Subject,
    WebhookEntityV1 Environment,
    string Slot,
    [property: Description("What put it right: Check, a drift check that found nothing changed, or Deployment.")] string ResolvedBy,
    WebhookGroupV1 Owner,
    [property: Description("The component or resource in the Portal.")] string Link);

// ── Webhooks ──

[Description("A test of the endpoint: any 2xx it is answered with connects the webhook.")]
public sealed record WebhookVerificationV1(
    WebhookEntityV1 Webhook,
    WebhookGroupV1 Owner,
    string Message);
