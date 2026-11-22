namespace Lembos.Core.Delivery;

/// <summary>
/// One slot as its order is read: its name, and the slots of its environment that it is rolled out after.
/// </summary>
public sealed record OrderedSlot(string Name, IReadOnlyList<string> DependsOn);

/// <summary>
/// An environment's slots in the order a release reaches them (ADR005). Each slot names the slots it depends on, and a
/// release deploys to a slot once every slot it depends on is deployed. Slots run in parallel unless one depends on
/// another.
/// </summary>
/// <remarks>
/// <para>
/// One rule for a release's groups, an environment's provision and the pages that show the order, so the order an
/// author set means the same everywhere.
/// </para>
/// <para>
/// A slot that depends on one outside the slots given (draining, or not deployed to) waits for what that one waits for
/// among them (<see cref="WaitsFor"/>). In <see cref="Rounds"/> it waits for nothing among them.
/// </para>
/// </remarks>
public static class SlotOrder
{
    /// <summary>
    /// The slots grouped into rounds, earliest first: the slots that depend on none first, then each slot in the
    /// earliest round after every slot it depends on. Each round keeps the slots in the order given.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<string>> Rounds(IEnumerable<OrderedSlot> slots)
    {
        ArgumentNullException.ThrowIfNull(slots);

        var given = slots.ToList();

        if (FindCycle(given) is { } cycle)
            throw new InvalidOperationException($"Slot '{cycle}' depends on itself through the slots it depends on.");

        var byName = given.ToDictionary(slot => slot.Name, StringComparer.Ordinal);
        var depth = new Dictionary<string, int>(StringComparer.Ordinal);

        int DepthOf(OrderedSlot slot)
        {
            if (depth.TryGetValue(slot.Name, out var known))
                return known;

            var before = slot.DependsOn.Where(byName.ContainsKey).Select(name => DepthOf(byName[name])).ToList();
            return depth[slot.Name] = before.Count == 0 ? 0 : before.Max() + 1;
        }

        return
        [
            .. given.GroupBy(DepthOf)
                .OrderBy(round => round.Key)
                .Select(round => (IReadOnlyList<string>)[.. round.Select(slot => slot.Name)])
        ];
    }

    /// <summary>
    /// For each slot of <paramref name="among"/>, the slots of <paramref name="among"/> that it waits for: those it
    /// depends on, directly or through slots left out of <paramref name="among"/>, without one that another of them
    /// already waits for. A release orders its groups this way in an environment where it deploys to some of the slots.
    /// </summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> WaitsFor(IEnumerable<OrderedSlot> slots, IEnumerable<string> among)
    {
        ArgumentNullException.ThrowIfNull(slots);
        ArgumentNullException.ThrowIfNull(among);

        var byName = slots.ToDictionary(slot => slot.Name, StringComparer.Ordinal);
        var wanted = among.Distinct(StringComparer.Ordinal).ToList();

        HashSet<string> Below(string name)
        {
            var found = new HashSet<string>(StringComparer.Ordinal);
            var frontier = new Stack<string>(byName.GetValueOrDefault(name)?.DependsOn ?? []);

            while (frontier.TryPop(out var next))
            {
                if (next != name && found.Add(next) && byName.TryGetValue(next, out var slot))
                {
                    foreach (var further in slot.DependsOn)
                        frontier.Push(further);
                }
            }

            return found;
        }

        var below = wanted.ToDictionary(name => name, Below, StringComparer.Ordinal);

        return wanted.ToDictionary(
            name => name,
            name =>
            {
                var before = wanted.Where(below[name].Contains).ToList();
                return (IReadOnlyList<string>)[.. before.Where(slot => !before.Any(other => other != slot && below[other].Contains(slot)))];
            },
            StringComparer.Ordinal);
    }

    /// <summary>
    /// <paramref name="rounds"/> fitted to <paramref name="slots"/>: each slot once, in the first round that names it.
    /// A slot not among them is dropped, an empty round is dropped, and each slot that no round names gets a last round
    /// of its own, in the order given. A stage's own order handles a change to its slots this way (ADR015).
    /// </summary>
    /// <remarks>
    /// An added slot goes last, not where the environment's order would put it, so it never deploys beside slots that
    /// the author meant to come first.
    /// </remarks>
    public static IReadOnlyList<IReadOnlyList<string>> Fit(
        IEnumerable<IEnumerable<string>> rounds, IReadOnlyList<string> slots)
    {
        ArgumentNullException.ThrowIfNull(rounds);
        ArgumentNullException.ThrowIfNull(slots);

        var wanted = slots.ToHashSet(StringComparer.Ordinal);
        var placed = new HashSet<string>(StringComparer.Ordinal);
        var fitted = new List<IReadOnlyList<string>>();

        foreach (var round in rounds)
        {
            var kept = (round ?? []).Where(slot => wanted.Contains(slot) && placed.Add(slot)).ToList();

            if (kept.Count > 0)
                fitted.Add(kept);
        }

        fitted.AddRange(slots.Distinct(StringComparer.Ordinal).Where(placed.Add).Select(slot => (IReadOnlyList<string>)[slot]));
        return fitted;
    }

    /// <summary>
    /// For each slot of <paramref name="among"/>, the slots of <paramref name="among"/> that it waits for under a
    /// stage's own <paramref name="rounds"/>: every slot of the nearest earlier round that has any of them, and none in
    /// the first. A round with none of them is skipped, as a slot left out is in an environment's order.
    /// </summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> WaitsInRounds(
        IReadOnlyList<IReadOnlyList<string>> rounds, IEnumerable<string> among)
    {
        ArgumentNullException.ThrowIfNull(rounds);
        ArgumentNullException.ThrowIfNull(among);

        var wanted = among.Distinct(StringComparer.Ordinal).ToList();
        var waits = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        IReadOnlyList<string> before = [];

        foreach (var round in Fit(rounds, wanted))
        {
            foreach (var slot in round)
                waits[slot] = before;

            before = round;
        }

        return waits;
    }

    /// <summary>
    /// A slot that depends on itself through the slots it depends on, or null. An order with one is refused.
    /// </summary>
    public static string? FindCycle(IEnumerable<OrderedSlot> slots)
    {
        ArgumentNullException.ThrowIfNull(slots);

        var byName = slots.ToDictionary(slot => slot.Name, StringComparer.Ordinal);
        var done = new HashSet<string>(StringComparer.Ordinal);
        var walking = new HashSet<string>(StringComparer.Ordinal);

        string? Walk(string name)
        {
            if (done.Contains(name) || !byName.TryGetValue(name, out var slot))
                return null;
            if (!walking.Add(name))
                return name;

            foreach (var before in slot.DependsOn)
            {
                if (Walk(before) is { } cycle)
                    return cycle;
            }

            walking.Remove(name);
            done.Add(name);
            return null;
        }

        return byName.Keys.Select(Walk).FirstOrDefault(cycle => cycle is not null);
    }
}
