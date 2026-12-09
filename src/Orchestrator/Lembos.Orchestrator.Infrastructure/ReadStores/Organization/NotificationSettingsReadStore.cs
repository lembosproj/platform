using Lembos.Core.Organization;
using Lembos.Orchestrator.Application.Organization.Notifications;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.ReadStores.Organization;

internal sealed class NotificationSettingsReadStore(OrchestratorDbContext context) : INotificationSettingsReadStore
{
    public async Task<(string? AccountEmail, IReadOnlyList<NotificationDestinationModel> Destinations)> OwnAsync(
        Guid userId,
        CancellationToken ct = default)
    {
        var email = await context.Users.AsNoTracking()
            .Where(user => user.Id == userId)
            .Select(user => user.Email)
            .FirstOrDefaultAsync(ct);
        var own = await context.NotificationDestinations.AsNoTracking()
            .Where(destination => destination.OwnerType == DestinationOwner.Person && destination.OwnerId == userId)
            .ToListAsync(ct);

        return (email, [.. own.OrderBy(destination => destination.Channel).Select(destination => Map(destination, email))]);
    }

    public async Task<IReadOnlyList<(Guid GroupId, string GroupName, IReadOnlyList<string> Ancestors, IReadOnlyList<NotificationDestinationModel> Destinations)>> GroupsOfAsync(
        Guid userId,
        CancellationToken ct = default)
    {
        var groups = await context.Groups.AsNoTracking()
            .Where(group => group.Members.Any(member => member.Id == userId))
            .OrderBy(group => group.Name)
            .Select(group => new { group.Id, group.Name })
            .ToListAsync(ct);

        var ids = groups.Select(group => group.Id).ToList();
        var destinations = (await context.NotificationDestinations.AsNoTracking()
                .Where(destination => destination.OwnerType == DestinationOwner.Group && ids.Contains(destination.OwnerId))
                .ToListAsync(ct))
            .ToLookup(destination => destination.OwnerId);
        var tree = await UpwardsFromAsync(ids, ct);

        return
        [
            .. groups.Select(group => (group.Id, group.Name, AncestorsOf(group.Id, tree),
                (IReadOnlyList<NotificationDestinationModel>)
                [
                    .. destinations[group.Id]
                        .OrderBy(destination => destination.Address.To)
                        .Select(destination => Map(destination, accountEmail: null))
                ]))
        ];
    }

    /// <summary>The groups and every group above them, one level per query: a hierarchy is a few levels deep.</summary>
    private async Task<Dictionary<Guid, (string Name, Guid? ParentId)>> UpwardsFromAsync(
        IReadOnlyCollection<Guid> ids,
        CancellationToken ct)
    {
        var tree = new Dictionary<Guid, (string Name, Guid? ParentId)>();

        for (var wanted = ids.ToList(); wanted.Count > 0;)
        {
            var level = await context.Groups.AsNoTracking()
                .Where(group => wanted.Contains(group.Id))
                .Select(group => new { group.Id, group.Name, group.ParentGroupId })
                .ToListAsync(ct);

            foreach (var group in level)
                tree[group.Id] = (group.Name, group.ParentGroupId);

            wanted = [.. level.Select(group => group.ParentGroupId).OfType<Guid>().Distinct().Where(id => !tree.ContainsKey(id))];
        }

        return tree;
    }

    private static IReadOnlyList<string> AncestorsOf(Guid groupId, Dictionary<Guid, (string Name, Guid? ParentId)> tree)
    {
        var ancestors = new List<string>();

        for (var parent = tree[groupId].ParentId; parent is { } id && tree.TryGetValue(id, out var above); parent = above.ParentId)
            ancestors.Add(above.Name);

        ancestors.Reverse();
        return ancestors;
    }

    /// <param name="accountEmail">The owner's account email, for a person's own email. A group has none.</param>
    internal static NotificationDestinationModel Map(NotificationDestination destination, string? accountEmail) =>
        new(
            destination.Id,
            destination.Channel.ToString(),
            NotificationAddressMapping.ToModel(destination.Address, accountEmail),
            [.. destination.Topics.Select(topic => topic.ToString())],
            destination.IncludeSubgroups,
            destination.IsPaused,
            destination.Connection.ToString(),
            destination.ConnectedAt,
            destination.CodeExpiresAt);
}

internal sealed class NotificationDeliveryReadStore(OrchestratorDbContext context) : INotificationDeliveryReadStore
{
    public async Task<NotificationDeliveryModel?> GetAsync(Guid id, CancellationToken ct = default)
    {
        if (await context.NotificationDeliveries.AsNoTracking().FirstOrDefaultAsync(delivery => delivery.Id == id, ct)
                is not { } delivery
            || await context.NotificationDestinations.AsNoTracking()
                    .FirstOrDefaultAsync(destination => destination.Id == delivery.DestinationId, ct)
                is not { } destination)
        {
            return null;
        }

        // A person's own email goes to their account's address as it is now, not as it was when they turned it on —
        // and to nobody once the account is no longer active: archived since it was owed, it is not theirs to read.
        var person = destination.OwnerType == DestinationOwner.Person
            ? await context.Users.AsNoTracking()
                .Where(user => user.Id == destination.OwnerId)
                .Select(user => new { user.Email, user.Status })
                .FirstOrDefaultAsync(ct)
            : null;

        var skip = destination.OwnerType == DestinationOwner.Person && person?.Status != PrincipalStatus.Active
            ? "The recipient's account is no longer active, so nothing was sent."
            : null;
        var to = NotificationAddressMapping.ToModel(destination.Address, skip is null ? person?.Email : null);

        var sentBecause = (destination.OwnerType, destination.Channel) switch
        {
            (DestinationOwner.Person, NotificationChannel.Slack or NotificationChannel.Teams) =>
                $"You get this because {destination.Channel} is on for {Wording(delivery.Topic)} in your notification "
                + "settings.",
            (DestinationOwner.Person, _) =>
                $"You get this because email is on for {Wording(delivery.Topic)} in your notification settings.",
            (_, NotificationChannel.Slack or NotificationChannel.Teams) =>
                $"Posted here because this channel receives {Wording(delivery.Topic)} for "
                + $"{await GroupNameAsync(destination.OwnerId, ct)}.",
            _ => $"You get this because this address receives {Wording(delivery.Topic)} for "
                 + $"{await GroupNameAsync(destination.OwnerId, ct)}."
        };

        return new NotificationDeliveryModel(
            delivery.Id,
            to,
            delivery.Topic.ToString(),
            delivery.Title,
            delivery.Summary,
            LinkPath(delivery),
            delivery.Status.ToString(),
            skip,
            sentBecause,
            Label(delivery.Topic),
            Severity(delivery.Topic),
            delivery.Settlement,
            delivery.PostedIn,
            delivery.PostedAs,
            delivery.Settlement is { } settlement ? NotificationMap.SeverityOf(settlement) : null);
    }

    private static string Label(NotificationTopic topic) => topic switch
    {
        NotificationTopic.PlanApprovalNeeded => "Plan approval",
        NotificationTopic.ReleaseApprovalNeeded => "Release approval",
        NotificationTopic.InstanceWorkFailed => "Failed work at an instance",
        NotificationTopic.ReleaseFailed => "Failed release",
        NotificationTopic.CheckFailed => "Failed check",
        _ => topic.ToString()
    };

    // What waits on somebody's decision is a warning; everything else told is a failure (ADR019).
    private static string Severity(NotificationTopic topic) =>
        topic is NotificationTopic.PlanApprovalNeeded or NotificationTopic.ReleaseApprovalNeeded ? "Warning" : "Error";

    private async Task<string> GroupNameAsync(Guid groupId, CancellationToken ct) =>
        await context.Groups.AsNoTracking()
            .Where(group => group.Id == groupId)
            .Select(group => group.Name)
            .FirstOrDefaultAsync(ct)
        ?? "a group";

    private static string Wording(NotificationTopic topic) => topic switch
    {
        NotificationTopic.PlanApprovalNeeded => "plan approvals",
        NotificationTopic.ReleaseApprovalNeeded => "release approvals",
        NotificationTopic.InstanceWorkFailed => "failed work at instances",
        NotificationTopic.ReleaseFailed => "failed releases",
        NotificationTopic.CheckFailed => "failed checks",
        _ => topic.ToString()
    };

    /// <summary>
    /// A person's delivery links to the notification's details in their inbox. A group's has no inbox entry, so it
    /// links to the Portal's redirect for the page it opens.
    /// </summary>
    private static string LinkPath(NotificationDelivery delivery)
    {
        if (delivery.NotificationId is { } notificationId)
            return $"/notifications?open={notificationId}";

        var page = delivery.Opens;
        var query = new List<string> { $"type={Uri.EscapeDataString(page.Type)}", $"id={page.Id}" };

        if (page.Slot is { } slot)
            query.Add($"slot={Uri.EscapeDataString(slot)}");
        if (page.ReleaseId is { } release)
            query.Add($"release={release}");
        if (page.Version is { } version)
            query.Add($"version={Uri.EscapeDataString(version)}");
        if (page.WorkflowId is { } workflow)
            query.Add($"workflow={workflow}");

        return $"/go?{string.Join('&', query)}";
    }
}
