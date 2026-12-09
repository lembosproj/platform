using Lembos.Components.Icons;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Platform.Environments;
using Lembos.Portal.Components.Shared.Workflows;
using MudBlazor;

namespace Lembos.Portal.Components.Shared.Notifications;

/// <summary>
/// The inbox's topics as the Portal names and marks them. They are the closed set that the Orchestrator sends as
/// strings.
/// </summary>
public static class NotificationTopics
{
    public const string PlanApprovalNeeded = "PlanApprovalNeeded";
    public const string ReleaseApprovalNeeded = "ReleaseApprovalNeeded";
    public const string InstanceWorkFailed = "InstanceWorkFailed";
    public const string ReleaseFailed = "ReleaseFailed";
    public const string CheckFailed = "CheckFailed";
    public const string DrainOverdue = "DrainOverdue";
    public const string ReleaseAwaitsDependency = "ReleaseAwaitsDependency";
    public const string InstanceDrifted = "InstanceDrifted";

    /// <summary>Every topic, in the order the filter offers them. Topics that wait on the reader come first.</summary>
    public static IReadOnlyList<(string Value, string Text)> Options { get; } =
    [
        (PlanApprovalNeeded, "Plan approvals"),
        (ReleaseApprovalNeeded, "Release approvals"),
        (InstanceWorkFailed, "Failed work at instances"),
        (ReleaseFailed, "Failed releases"),
        (CheckFailed, "Failed checks"),
        (DrainOverdue, "Overdue drains"),
        (ReleaseAwaitsDependency, "Releases waiting for a dependency"),
        (InstanceDrifted, "Drifted instances")
    ];

    /// <summary>One notification's topic in a word or two, as its chip shows it.</summary>
    public static string Singular(string topic) => topic switch
    {
        PlanApprovalNeeded => "Plan approval",
        ReleaseApprovalNeeded => "Release approval",
        InstanceWorkFailed => "Failed work at an instance",
        ReleaseFailed => "Failed release",
        CheckFailed => "Failed check",
        DrainOverdue => "Overdue drain",
        ReleaseAwaitsDependency => "Waiting for a dependency",
        InstanceDrifted => "Drift found",
        _ => topic
    };

    /// <summary>
    /// Whether the topic asks the reader to decide. It stays open until something answers it, read or not.
    /// </summary>
    public static bool AsksForADecision(string topic) => topic is PlanApprovalNeeded or ReleaseApprovalNeeded;

    /// <summary>
    /// Who a topic is sent to, as the Orchestrator decides it (ADR019). It is shown here so a reader knows why they got
    /// it.
    /// </summary>
    public static string Reaches(string topic) => topic switch
    {
        PlanApprovalNeeded or ReleaseApprovalNeeded =>
            "Whoever could approve it, in the nearest group that has anybody who can.",
        InstanceWorkFailed or ReleaseFailed or ReleaseAwaitsDependency =>
            "Whoever started it, and whoever approves work in the nearest group that has anybody who can.",
        CheckFailed => "Whoever may change what failed, in the nearest group that has anybody who can.",
        DrainOverdue => "Whoever may deploy or tear down the placement, in the nearest group that has anybody who can.",
        InstanceDrifted => "Whoever may deploy the placement, and so put it back, in the nearest group that has anybody who can.",
        _ => string.Empty
    };

    /// <summary>
    /// Its glyph and colour: a decision waiting on the reader in the attention colour, a failure in the error colour.
    /// </summary>
    public static (string Icon, Color Color) Mark(string topic) => topic switch
    {
        PlanApprovalNeeded or ReleaseApprovalNeeded => (LembosIcons.Ui.AwaitingDecision, Color.Warning),
        CheckFailed or DrainOverdue => (LembosIcons.Ui.Warning, Color.Error),
        // Drift is a warning, never an error: nothing failed (ADR017).
        ReleaseAwaitsDependency or InstanceDrifted => (LembosIcons.Ui.Warning, Color.Warning),
        _ => (LembosIcons.Ui.Failed, Color.Error)
    };
}

/// <summary>
/// The channels besides the inbox, as the Orchestrator names them. They are offered only when the installation can send
/// to them.
/// </summary>
public static class NotificationChannels
{
    public const string Email = "Email";
    public const string Slack = "Slack";
    public const string Teams = "Teams";

    /// <summary>A channel's name as a column or a caption shows it.</summary>
    public static string Label(string channel) => channel switch
    {
        Email => "Email",
        Slack => "Slack",
        Teams => "Teams",
        _ => channel
    };

    /// <summary>
    /// Whether the reader's own destination on this channel is a chat that the app messages them in. A chat is
    /// connected by the code the app sends there. Email is not a chat: it goes to their account's address from the
    /// start.
    /// </summary>
    public static bool IsChat(string channel) => channel is Slack or Teams;

    /// <summary>
    /// The glyph that a channel without a vendor's mark draws instead, so each channel in a row still has one shape.
    /// </summary>
    public static string? Glyph(string channel) => channel == Email ? LembosIcons.Ui.Email : null;
}

/// <summary>A destination's address as a reader knows it: a chat by its name, and an email by its address.</summary>
public static class NotificationAddresses
{
    /// <summary>
    /// What a row or a sheet calls it. A chat is called by the name it had when it was added, because a Teams channel's
    /// id is a long string that means nothing to a reader. An email is called by its address.
    /// </summary>
    public static string Shown(INotificationAddressFields address) => address switch
    {
        IAccountEmailAddressFields account => account.Address ?? "your account's email",
        IEmailAddressFields email => email.Email,
        ISlackMemberAddressFields member => member.Name ?? member.MemberId,
        ISlackChannelAddressFields channel => channel.Name ?? channel.ChannelId,
        ITeamsUserAddressFields user => user.Name ?? user.ObjectId,
        ITeamsChannelAddressFields channel => channel.Name ?? channel.ChannelId,
        _ => address.Type
    };

    /// <summary>
    /// The id behind a chat's name, for a caption under it. Null where the address is shown as it is.
    /// </summary>
    public static string? Behind(INotificationAddressFields address) => address switch
    {
        ISlackMemberAddressFields { Name: not null } member => member.MemberId,
        ISlackChannelAddressFields { Name: not null } channel => channel.ChannelId,
        ITeamsUserAddressFields { Name: not null } user => user.ObjectId,
        ITeamsChannelAddressFields { Name: not null } channel => channel.ChannelId,
        _ => null
    };
}

/// <summary>A destination's status, as the Orchestrator sends it.</summary>
public static class NotificationDestinations
{
    /// <summary>
    /// Added, and waiting for somebody to enter the code sent there; nothing else is sent until then.
    /// </summary>
    public const string Pending = "Pending";

    /// <summary>
    /// One of the reader's own channels that waits for its address before anything else: their Slack member id, or the
    /// email that Teams knows them by.
    /// </summary>
    public const string None = "None";

    public const string Connected = "Connected";
}

/// <summary>Where a notification opens: its details, and the page its decision or its fix is made on.</summary>
public static class NotificationLinks
{
    /// <summary>The query parameter naming the notification open beside the list.</summary>
    public const string OpenParam = "open";

    /// <summary>
    /// The notification open beside the inbox: what happened, its status, and the link to where it is answered. Every
    /// list of notifications leads here first (ADR019).
    /// </summary>
    public static string Details(Guid id) => $"/notifications?{OpenParam}={id}";

    /// <summary>
    /// The address for what the Orchestrator says it opens, or null for a type the Portal has no page for.
    /// </summary>
    /// <param name="type">The entity type of the page, as the Orchestrator names it.</param>
    /// <param name="slot">
    /// On an environment, the slot to open. On a component or a resource, the slot it is placed in, as for an overdue
    /// drain. That opens its Distribution tab, where each placement is listed.
    /// </param>
    /// <param name="releaseId">A release workflow to open, as a workflow.</param>
    /// <param name="version">On a versioned page, the version to open: the Versions tab with it open.</param>
    /// <param name="workflowId">
    /// A workflow to open on its subject's Activity tab: an approval or a failure of one of its groups, a failed check,
    /// or the drift check that found drift.
    /// </param>
    public static string? HrefFor(
        string type, Guid id, string? slot = null, Guid? releaseId = null, string? version = null, Guid? workflowId = null)
    {
        if (PageOf(type) is not { } page)
            return null;

        var href = page.HrefFor(id);

        return (type, workflowId ?? releaseId) switch
        {
            // A release is a workflow too, so any subject with an Activity opens either the same way.
            ("environment", { } workflow) => EnvironmentLinks.Workflow(id, workflow),
            (_, { } workflow) => WorkflowLinks.Workflow(href, workflow),
            ("environment", null) when slot is { Length: > 0 } => EnvironmentLinks.Slot(id, slot),
            ("component" or "resource", null) when slot is { Length: > 0 } => $"{href}?tab={TabKeys.Distribution}",
            (_, null) when version is { Length: > 0 } => $"{href}?tab={TabKeys.Versions}&version={Uri.EscapeDataString(version)}",
            _ => href
        };
    }

    /// <summary>The type's own pages, where it has them.</summary>
    private static EntityType? PageOf(string type) =>
        EntityTypes.All.FirstOrDefault(candidate => candidate.TypeName == type && candidate.Built);
}
