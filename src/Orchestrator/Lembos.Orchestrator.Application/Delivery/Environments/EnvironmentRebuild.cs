using Lembos.Core.Delivery;

namespace Lembos.Orchestrator.Application.Delivery.Environments;

/// <summary>
/// Whether a torn-down environment can be built again, and which slots that brings back (ADR012). The Rebuild command,
/// Publish and rebuild and the read side all use this one rule, so the Portal offers only what the server accepts.
/// </summary>
/// <remarks>
/// An environment is torn down once its foundation is: a teardown of the environment takes every slot first, and a
/// slot torn down on its own leaves the foundation standing and comes back with its own Recreate. Rebuilding brings
/// back every torn-down slot the version declares, because none of them can stand without the foundation.
/// </remarks>
public static class EnvironmentRebuild
{
    /// <summary>Whether the environment is torn down: its foundation was built and a teardown took it.</summary>
    public static bool IsTornDown(InstanceLifecycle? foundation) => foundation == InstanceLifecycle.TornDown;

    /// <summary>The slots a rebuild brings back: each torn-down slot that <paramref name="declared"/> names.</summary>
    /// <param name="slots">Each slot of the environment, by name, with its lifecycle.</param>
    /// <param name="declared">The slots the version it is built from declares.</param>
    public static IReadOnlyList<string> SlotsOf(
        IEnumerable<(string SlotName, InstanceLifecycle Lifecycle)> slots, IEnumerable<string> declared)
    {
        var names = declared.ToHashSet(StringComparer.Ordinal);

        return
        [
            .. slots
                .Where(slot => slot.Lifecycle == InstanceLifecycle.TornDown && names.Contains(slot.SlotName))
                .Select(slot => slot.SlotName)
                .Order(StringComparer.Ordinal)
        ];
    }

    /// <summary>Why the torn-down environment cannot be rebuilt now. Null where it can.</summary>
    /// <param name="environmentName">The environment, as the refusal names it.</param>
    /// <param name="isArchived">Whether the environment is archived, so nothing new is built in it.</param>
    /// <param name="versionTag">The version it would be built from; null where none is in force.</param>
    /// <param name="slots">The slots it would bring back (<see cref="SlotsOf"/>).</param>
    public static string? Refusal(
        string environmentName, bool isArchived, string? versionTag, IReadOnlyCollection<string> slots) =>
        isArchived ? $"'{environmentName}' is archived, so nothing new is built in it. Restore it first."
        : versionTag is null ? $"'{environmentName}' has no version in force, so nothing says what to build."
        : slots.Count == 0
            ? $"Version '{versionTag}' declares none of the slots the teardown took down, so nothing would stand on "
              + "the foundation."
        : null;

    /// <summary>What publishing a version over a torn-down environment does, said before it is published.</summary>
    /// <param name="slots">The slots Publish and rebuild would bring back.</param>
    public static string PublishDetail(IReadOnlyCollection<string> slots) =>
        slots.Count == 0
            ? "Nothing stands, and this version declares none of the slots the teardown took down, so publishing "
              + "brings it into force and builds nothing."
            : $"Nothing stands. Publish and rebuild builds the foundation and {SlotsInWords(slots)} from this version, "
              + "as one build. Publishing without building only brings the version into force.";

    /// <summary>"slot eu", "slots eu and us".</summary>
    public static string SlotsInWords(IReadOnlyCollection<string> slots) =>
        slots.Count == 1
            ? $"slot '{slots.First()}'"
            : $"slots {string.Join(", ", slots.SkipLast(1).Select(slot => $"'{slot}'"))} and '{slots.Last()}'";
}

/// <summary>What a Rebuild of a torn-down environment brings back, and whether it can run now.</summary>
/// <param name="SlotNames">The slots it builds with the foundation: each torn-down slot the version declares.</param>
/// <param name="TornDownAt">When the teardown took the foundation away; null where that is not known.</param>
/// <param name="Refusal">Why it cannot be rebuilt now; null where it can.</param>
public sealed record EnvironmentRebuildModel(IReadOnlyList<string> SlotNames, DateTimeOffset? TornDownAt, string? Refusal);
