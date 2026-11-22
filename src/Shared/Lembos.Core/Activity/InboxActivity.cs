namespace Lembos.Core.Activity;

/// <summary>
/// How a change to a person's inbox is announced on the entity-activity subscription: one type, whose id is the
/// person's, on the type's topic only (ADR019).
/// </summary>
/// <remarks>
/// One topic carries every inbox, so the Portal's watcher follows it once per pod and each circuit's bell reacts only
/// to its own person's id. Only the watcher's permission receives it, because an announcement says whose inbox changed
/// and when, and that is about a person.
/// </remarks>
public static class InboxActivity
{
    public const string Type = "inbox";
}
