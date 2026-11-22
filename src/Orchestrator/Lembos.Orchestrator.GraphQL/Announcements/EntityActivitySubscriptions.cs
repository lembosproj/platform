using System.Runtime.CompilerServices;
using HotChocolate.Resolvers;
using HotChocolate.Subscriptions;
using Lembos.Core.Activity;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Announcements;
using Lembos.Orchestrator.GraphQL.Execution;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Lembos.Orchestrator.GraphQL.Announcements;

/// <summary>
/// Announces changes to an entity, or to the set of rows of a type, as they happen. The page re-reads (ADR013).
/// </summary>
/// <remarks>
/// It carries no history. A subscriber reads to find out the current state.
/// </remarks>
[ExtendObjectType(OperationTypeNames.Subscription)]
public static partial class EntityActivitySubscriptions
{
    /// <param name="entityId">
    /// The entity the reader has open. The field announces its own changes and the changes of everything that names
    /// it as a parent.
    /// </param>
    /// <param name="entityType">
    /// The kebab-case type the reader is listing. The field announces rows created, archived, restored and deleted,
    /// but not changes to existing rows. The caller gives exactly one of the two arguments.
    /// </param>
    [Subscribe(With = nameof(SubscribeToEntityActivityAsync))]
    [FilteredByReadPermission]
    public static EntityActivity OnEntityActivity(
        Guid? entityId,
        string? entityType,
        [EventMessage] EntityActivity activity) => activity;

    /// <summary>
    /// The topic, filtered to the types this subscriber may read (ADR013). It ends when the host stops, for the
    /// reason given on <c>ExecutionSubscriptions.SubscribeToExecutionLogAsync</c>.
    /// </summary>
    /// <remarks>
    /// The principal comes from the request's services, not from a parameter. A host that composes the schema
    /// without a principal (the exporter, the schema tests) would otherwise turn the parameter into an argument.
    /// </remarks>
    public static async IAsyncEnumerable<EntityActivity> SubscribeToEntityActivityAsync(
        Guid? entityId,
        string? entityType,
        IResolverContext context,
        ITopicEventReceiver receiver,
        IHostApplicationLifetime lifetime,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var topic = TopicEntityActivityChannel.TopicFor(entityId, entityType);

        var readable = EntityReadPermissions.ReadableWith(
            context.Services.GetRequiredService<ICurrentPrincipal>().Permissions.Select(permission => permission.ToString()));

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken, lifetime.ApplicationStopping);

        var stream = await receiver.SubscribeAsync<EntityActivity>(topic, linked.Token);

        await foreach (var activity in ReadableActivity.Of(stream.ReadEventsAsync(), readable).WithCancellation(linked.Token))
            yield return activity;
    }
}

/// <summary>The per-event half of the subscription's authorization.</summary>
/// <remarks>
/// A class of its own because every public static method on the subscription type becomes a schema field.
/// </remarks>
public static class ReadableActivity
{
    /// <summary>The announcements of <paramref name="stream"/> whose type the subscriber may read.</summary>
    public static async IAsyncEnumerable<EntityActivity> Of(
        IAsyncEnumerable<EntityActivity> stream,
        IReadOnlySet<string> readable,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await foreach (var activity in stream.WithCancellation(cancellationToken))
        {
            if (readable.Contains(activity.Type))
                yield return activity;
        }
    }
}

/// <summary>
/// Publishes one announcement on the entity's topic, on each parent's topic and, when the row joins or leaves its
/// type's set, on the type's topic (ADR013).
/// </summary>
public sealed class TopicEntityActivityChannel(ITopicEventSender sender) : IEntityActivityChannel
{
    public async Task PublishAsync(EntityActivity activity, CancellationToken ct = default)
    {
        foreach (var topic in TopicsFor(activity))
            await sender.SendAsync(topic, activity, ct);
    }

    /// <remarks>
    /// Published on the inbox type's topic, not the person's, so each Portal pod holds one stream for everybody
    /// signed in (ADR019).
    /// </remarks>
    public Task PublishInboxAsync(Guid recipientId, CancellationToken ct = default) =>
        sender.SendAsync(
            TopicForType(InboxActivity.Type),
            new EntityActivity(recipientId, InboxActivity.Type, EntityChanges.Changed, ConcurrencyToken: 0, DateTimeOffset.UtcNow, Parents: []),
            ct).AsTask();

    /// <summary>Every topic one announcement goes to, deduplicated.</summary>
    public static IEnumerable<string> TopicsFor(EntityActivity activity)
    {
        var topics = new HashSet<string>(StringComparer.Ordinal) { TopicFor(activity.Id) };

        foreach (var parent in activity.Parents)
            topics.Add(TopicFor(parent));

        if (EntityChanges.AltersPopulation(activity.Change))
            topics.Add(TopicForType(activity.Type));

        return topics;
    }

    /// <summary>The topic for a subscriber's arguments: one of the two, never both and never neither.</summary>
    public static string TopicFor(Guid? entityId, string? entityType) =>
        (entityId, entityType) switch
        {
            ({ } id, null) => TopicFor(id),
            (null, { Length: > 0 } type) => TopicForType(type),
            _ => throw new GraphQLException(
                ErrorBuilder.New()
                    .SetMessage("Name either an entityId or an entityType, and not both.")
                    .SetCode("VALIDATION")
                    .Build())
        };

    public static string TopicFor(Guid entityId) => $"entity-activity-{entityId}";

    /// <summary>The topic a population's arrivals and departures are announced on.</summary>
    public static string TopicForType(string entityType) => $"entity-activity-type-{entityType}";
}
