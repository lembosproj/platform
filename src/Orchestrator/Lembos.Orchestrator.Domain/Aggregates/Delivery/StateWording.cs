using static Lembos.Orchestrator.Domain.SeedWork.EventWording;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery;

/// <summary>
/// How a placement's events describe what changed between two of its states: what was asked for, and what is there.
/// </summary>
/// <remarks>
/// The events carry each state as it renders, <c>blueprint=blueprint-version:…, artifact=-, inputs={…}</c>. The
/// sentence names only which parts differ, such as a new build or other inputs, and the payload keeps the rest.
/// </remarks>
internal static class StateWording
{
    /// <summary>The parts a state renders, in the order it renders them, and what a sentence calls each.</summary>
    private static readonly (string Key, string Noun)[] Parts =
    [
        ("environment-version", "environment version"),
        ("blueprint", "blueprint version"),
        ("artifact", "build"),
        ("inputs", "inputs")
    ];

    /// <summary><c>Desired state in slot blue changed: new build and inputs</c>.</summary>
    public static string DesiredChanged(string slot, string previous, string next) =>
        Differences(previous, next) is { Count: > 0 } parts
            ? $"Desired state in slot {slot} changed: new {List(parts)}"
            : $"Desired state in slot {slot} changed";

    /// <summary><c>Drift found in slot blue: 2 resources changed outside Lembos</c>.</summary>
    public static string Drifted(string slot, int count) =>
        $"Drift found in {Level(slot)}: {count} {(count == 1 ? "resource" : "resources")} changed outside Lembos";

    /// <summary>
    /// <c>Slot blue is out of date: build not as asked for</c>, or that nothing is built there. Out of date means a
    /// level is behind what its version asks for, which a build would change. It is never drift, which is a deployed
    /// thing changed outside Lembos.
    /// </summary>
    public static string OutOfDate(string? slot, string desired, string observed)
    {
        var level = Level(slot);
        var named = char.ToUpperInvariant(level[0]) + level[1..];

        return observed == "absent" ? $"{named} is out of date: nothing is there"
            : Differences(desired, observed) is { Count: > 0 } parts
                ? $"{named} is out of date: {List(parts)} not as asked for"
                : $"{named} is out of date";
    }

    /// <summary>An environment's level as a sentence names it mid-way: a slot by name, or its foundation.</summary>
    public static string Level(string? slot) => slot is null ? "the foundation" : $"slot {slot}";

    private static List<string> Differences(string left, string right)
    {
        var before = Read(left);
        var after = Read(right);

        return
        [
            .. Parts
                .Where(part => before.ContainsKey(part.Key) && after.ContainsKey(part.Key))
                .Where(part => Blank(before[part.Key]) != Blank(after[part.Key]))
                .Select(part => part.Noun)
        ];
    }

    /// <summary>
    /// The parts of a rendered state by key. Each is looked for after the one before it, so inputs may contain
    /// anything.
    /// </summary>
    private static Dictionary<string, string> Read(string state)
    {
        var found = new List<(string Key, int At)>();
        var from = 0;

        foreach (var (key, _) in Parts)
        {
            var at = state.IndexOf($"{key}=", from, StringComparison.Ordinal);
            if (at < 0 || (at > 0 && !state.AsSpan(0, at).EndsWith(", ")))
                continue;

            found.Add((key, at));
            from = at + key.Length + 1;
        }

        return found
            .Select((part, index) =>
            {
                var start = part.At + part.Key.Length + 1;
                var end = index + 1 < found.Count ? found[index + 1].At - 2 : state.IndexOf(", health=", start, StringComparison.Ordinal);
                return (part.Key, Value: state[start..(end < start ? state.Length : end)]);
            })
            .ToDictionary(part => part.Key, part => part.Value, StringComparer.Ordinal);
    }

    /// <summary>"-" and nothing are both no value, as the two states spell it.</summary>
    private static string Blank(string value) => value.Trim() is "" or "-" ? string.Empty : value.Trim();
}
