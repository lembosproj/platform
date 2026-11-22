using HotChocolate;
using Lembos.Core.Activity;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Announcements;
using Lembos.Orchestrator.GraphQL.Announcements;

namespace Lembos.Orchestrator.Api.Tests;

/// <summary>
/// Where one announcement goes, and who gets to hear it.
/// </summary>
[TestClass]
public class EntityActivitySubscriptionTests
{
    private static EntityActivity Activity(string change, params Guid[] parents) =>
        new(Guid.CreateVersion7(), "component", change, 3, DateTimeOffset.UtcNow, parents);

    // Why: the environment page and the component page each follow their own id, and a run reaches both
    // only because it is published on every parent as well as on itself.
    [TestMethod]
    public void AChangeIsPublishedOnItselfAndOnEveryParent()
    {
        var parent = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();
        var activity = Activity(EntityChanges.Changed, parent, other);

        var topics = TopicEntityActivityChannel.TopicsFor(activity).ToList();

        Assert.AreSequenceEqual(
            [
                TopicEntityActivityChannel.TopicFor(activity.Id),
                TopicEntityActivityChannel.TopicFor(parent),
                TopicEntityActivityChannel.TopicFor(other)
            ],
            topics, SequenceOrder.InAnyOrder);
    }

    // Why: a list follows the rows it shows by id and hears their changes that way. What it cannot know in
    // advance is a row arriving or leaving — and only that goes to the type, or every list of runs would
    // hear every step of every run.
    [TestMethod]
    public void OnlyArrivalsAndDeparturesReachTheTypeTopic()
    {
        var type = TopicEntityActivityChannel.TopicForType("component");

        Assert.DoesNotContain(type, TopicEntityActivityChannel.TopicsFor(Activity(EntityChanges.Changed)));
        Assert.Contains(type, TopicEntityActivityChannel.TopicsFor(Activity(EntityChanges.Created)));
        Assert.Contains(type, TopicEntityActivityChannel.TopicsFor(Activity(EntityChanges.Archived)));
        Assert.Contains(type, TopicEntityActivityChannel.TopicsFor(Activity(EntityChanges.Restored)));
        Assert.Contains(type, TopicEntityActivityChannel.TopicsFor(Activity(EntityChanges.Deleted)));
    }

    // Why: a parent that is also the entity, or named twice, would deliver one change twice to one page.
    [TestMethod]
    public void TopicsAreNeverRepeated()
    {
        var parent = Guid.CreateVersion7();
        var activity = Activity(EntityChanges.Changed, parent, parent);

        Assert.HasCount(2, TopicEntityActivityChannel.TopicsFor(activity).ToList());
    }

    // Why: one field carries every aggregate, so what a subscriber hears is decided per announcement by the
    // type it names. A reader of components who registers for an environment gets silence, which is what a
    // query for the same environment would answer with too.
    [TestMethod]
    public async Task ASubscriberHearsOnlyTheTypesTheyMayRead()
    {
        var readable = EntityReadPermissions.ReadableWith([PermissionNames.CatalogComponentsRead]);
        var component = new EntityActivity(Guid.CreateVersion7(), "component", EntityChanges.Changed, 1, DateTimeOffset.UtcNow, []);
        var user = new EntityActivity(Guid.CreateVersion7(), "user", EntityChanges.Changed, 1, DateTimeOffset.UtcNow, []);

        var heard = new List<EntityActivity>();
        await foreach (var activity in ReadableActivity.Of(Stream(user, component, user), readable))
            heard.Add(activity);

        Assert.AreSequenceEqual([component], heard);
    }

    // Why: an inbox's activity names a person and when they were told something. One stream of everybody's is how a
    // Portal pod keeps every bell current, so it is the watcher's alone; a person who subscribes to the type — any
    // role, every read — hears nothing, and follows their own inbox as themselves (ADR019).
    [TestMethod]
    public async Task AnInboxsActivity_IsHeardByThePortalsWatcher_AndByNoPerson()
    {
        var inbox = new EntityActivity(Guid.CreateVersion7(), InboxActivity.Type, EntityChanges.Changed, 0, DateTimeOffset.UtcNow, []);
        var person = EntityReadPermissions.ReadableWith(
            BuiltInRoles.AdministratorPermissions.Select(permission => permission.ToString()));
        var watcher = EntityReadPermissions.ReadableWith(
            BuiltInRoles.WatcherPermissions.Select(permission => permission.ToString()));

        var heardByPerson = new List<EntityActivity>();
        await foreach (var activity in ReadableActivity.Of(Stream(inbox), person))
            heardByPerson.Add(activity);

        var heardByWatcher = new List<EntityActivity>();
        await foreach (var activity in ReadableActivity.Of(Stream(inbox), watcher))
            heardByWatcher.Add(activity);

        Assert.IsEmpty(heardByPerson);
        Assert.AreSequenceEqual([inbox], heardByWatcher);
    }

    // Why: a subscriber has to say what they are following. Neither is a stream of everything, which no
    // page wants and the transport should not pay for; both is two things under one request.
    [TestMethod]
    public void ASubscriptionNamesExactlyOneKey()
    {
        Assert.ThrowsExactly<GraphQLException>(() => TopicEntityActivityChannel.TopicFor(null, null));
        Assert.ThrowsExactly<GraphQLException>(() => TopicEntityActivityChannel.TopicFor(Guid.CreateVersion7(), "component"));
    }

    private static async IAsyncEnumerable<EntityActivity> Stream(params EntityActivity[] activities)
    {
        foreach (var activity in activities)
        {
            await Task.Yield();
            yield return activity;
        }
    }
}
