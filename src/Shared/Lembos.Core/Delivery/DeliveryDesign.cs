namespace Lembos.Core.Delivery;

/// <summary>One slot of an environment, as the designer arranges it.</summary>
/// <param name="DependsOn">
/// The slots of the environment it is rolled out after. If none, it goes with the first.
/// </param>
/// <param name="Realised">Whether the slot exists now, rather than being only declared.</param>
/// <param name="DrainingUntil">The day a draining slot was asked to be empty by, if its drain set one.</param>
public sealed record DesignSlot(
    string Name,
    IReadOnlyList<string> DependsOn,
    string? State = null,
    bool Realised = true,
    DateTimeOffset? DrainingUntil = null);

/// <summary>One environment a version could run in, in the terms the designer needs and nothing else.</summary>
/// <param name="StageOrder">Promotion order, lowest first: the lane it sits in.</param>
/// <remarks>
/// Its own shape rather than a generated query type or a domain aggregate, so the same rules serve the Portal's
/// designer and the server's spec documents (ADR005).
/// </remarks>
public sealed record DesignEnvironment(
    Guid Id,
    string Name,
    string Stage,
    int StageOrder,
    bool IsProduction,
    IReadOnlyList<DesignSlot> Slots);

public sealed record DesignStage(string Value, int Order, bool IsProduction);

/// <summary>
/// One stage of a version's pipeline: an environment, the slots of it that the version runs in, and the stages it runs
/// after.
/// </summary>
/// <remarks>
/// A stage is one node of the release path, written under <see cref="Key"/>. A release enters it, deploys to its slots
/// in the environment's order (unless the stage sets its own <see cref="Rounds"/>), and leaves it. Two stages that name
/// the same stages to run after run at the same time. A stage that names none is entered straight after release.
/// </remarks>
public sealed class DesignBox
{
    public Guid EnvironmentId { get; init; }

    /// <summary>
    /// The environment's qualified name. The stage's key is made from it, unless the stage has a name of its own.
    /// </summary>
    public string EnvironmentName { get; init; } = string.Empty;

    /// <summary>
    /// What the stage is called, if the author named it. Its key is made from it. Null means the environment's name.
    /// </summary>
    public string? Name { get; set; }

    /// <summary>The key of the path node that the stage is written as.</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>
    /// Whether the stage keeps the key it was read with, because the designer's scheme makes that key from no name, as
    /// in a graph written through the API. Renaming the stage gives it a new key.
    /// </summary>
    public bool KeyAsWritten { get; set; }

    /// <summary>What the stage is called on screen: its own name, or its environment's.</summary>
    public string Title => Name ?? EnvironmentName;

    public List<string> Slots { get; set; } = [];

    /// <summary>
    /// The order a release deploys to <see cref="Slots"/>, as rounds of slots deployed together, if the stage sets its
    /// own (ADR015). Null means the environment's order.
    /// </summary>
    public IReadOnlyList<IReadOnlyList<string>>? Rounds { get; set; }

    /// <summary>The stages this one runs after. Empty means straight after release.</summary>
    public List<DesignBox> After { get; } = [];
}

public sealed record DesignEdge(string? From, string To);

/// <summary>
/// One environment's intent: the slots of it that the version asks for, and the stage's own order, if it set one.
/// </summary>
public sealed record DesignIntent(
    Guid EnvironmentId,
    IReadOnlyList<string> SlotNames,
    IReadOnlyList<IReadOnlyList<string>>? Rounds = null);

public sealed record StoredNode(string Key, Guid EnvironmentId);

public sealed record StoredEdge(string? From, string To);

/// <summary>Where a version runs and the order it gets there: a pipeline of stages (ADR005).</summary>
/// <remarks>
/// The stages are the graph. Nobody draws an edge: each stage is entered from every stage it runs after, or straight
/// after release if it runs after none. This gives the shape of the domain's release graph: any acyclic graph whose
/// nodes are environments, each once. The intent is derived too: each environment's slots are its stage's.
/// <para>
/// With <see cref="HasPath"/> off, the version declares no pipeline. The stages still say where it runs, no graph is
/// written, and its releases follow the server's path from the intent instead, one stage at a time (ADR015).
/// </para>
/// <para>
/// On-demand environments are outside the order: their stages are entered on their own and lead nowhere.
/// </para>
/// </remarks>
public sealed class DeliveryDesign
{
    private readonly Dictionary<Guid, int> _stageOrders = [];

    private DeliveryDesign(IEnumerable<DesignStage> stages) =>
        Stages = [.. stages.OrderBy(stage => stage.Order)];

    /// <summary>The stage vocabulary, in promotion order.</summary>
    public IReadOnlyList<DesignStage> Stages { get; }

    /// <summary>The ordered stages, one per environment the version runs in.</summary>
    public List<DesignBox> Boxes { get; } = [];

    /// <summary>Whether the version follows a pipeline. When off, only the intent is written.</summary>
    public bool HasPath { get; set; }

    public bool IsEmpty => Boxes.Count == 0;

    public static DeliveryDesign Empty(IEnumerable<DesignStage> stages) => new(stages);

    public DesignBox? BoxOf(Guid environmentId) =>
        Boxes.FirstOrDefault(box => box.EnvironmentId == environmentId);

    // ── Deriving ──

    /// <summary>
    /// The ordered stages by how far from release each one is: a column per depth. Stages that run at the same time
    /// share one.
    /// </summary>
    public IReadOnlyList<IReadOnlyList<DesignBox>> Columns()
    {
        var depths = new Dictionary<DesignBox, int>();

        return
        [
            .. Boxes
                .GroupBy(box => DepthOf(box, depths, 0))
                .OrderBy(column => column.Key)
                .Select(column => (IReadOnlyList<DesignBox>)[.. column.OrderBy(StageOrderOf)])
        ];
    }

    /// <summary>The column a stage sits in, counting from 0 at release.</summary>
    public int DepthOf(DesignBox box) => DepthOf(box, [], 0);

    private int DepthOf(DesignBox box, Dictionary<DesignBox, int> depths, int guard)
    {
        if (depths.TryGetValue(box, out var known))
            return known;

        var depth = box.After.Count == 0 || guard > Boxes.Count
            ? 0
            : box.After.Max(before => DepthOf(before, depths, guard + 1)) + 1;

        depths[box] = depth;
        return depth;
    }

    /// <summary>The intent: per environment, the slots of its stage.</summary>
    public IReadOnlyList<DesignIntent> Intent() =>
    [
        .. Boxes
            .Where(box => box.Slots.Count > 0)
            .Select(box => new DesignIntent(
                box.EnvironmentId,
                [.. box.Slots.Distinct(StringComparer.Ordinal)],
                box.Rounds is { } rounds ? SlotOrder.Fit(rounds, box.Slots) : null))
    ];

    /// <summary>The edges the stages state, or none when the version follows no pipeline.</summary>
    public IReadOnlyList<DesignEdge> Edges()
    {
        if (!HasPath)
            return [];

        var edges = new List<DesignEdge>();

        foreach (var box in Boxes)
        {
            if (box.After.Count == 0)
                edges.Add(new DesignEdge(null, box.Key));
            else
                edges.AddRange(box.After.Select(before => new DesignEdge(before.Key, box.Key)));
        }

        return edges;
    }

    /// <summary>
    /// What is wrong with the arrangement now, or null. Stated rather than enforced: the server checks the graph at
    /// publish, and a designer that refused what the domain allows would be a second set of rules.
    /// </summary>
    public string? Problem
    {
        get
        {
            if (Boxes.FirstOrDefault(box => box.Slots.Count == 0) is { } empty)
                return $"'{empty.EnvironmentName}' covers no slots";

            if (!HasPath)
                return null;

            var duplicate = Boxes
                .GroupBy(box => box.Key, StringComparer.Ordinal)
                .FirstOrDefault(group => group.Count() > 1);

            if (duplicate is not null)
                return $"Two stages are both called '{duplicate.Key}'";

            return Boxes.FirstOrDefault(box => string.IsNullOrWhiteSpace(box.Key)) is not null
                ? "A stage has no name"
                : null;
        }
    }

    // ── Editing ──

    /// <summary>Adds an environment as a stage, or returns the one it already has.</summary>
    /// <param name="slots">The slots of it the version runs in. Null takes every slot it can take new work in.</param>
    /// <param name="after">
    /// The stages it runs after. Null runs it after the stages of the nearest earlier stage in promotion order, at the
    /// same time as any already there. A new environment usually belongs there.
    /// </param>
    /// <param name="name">What the stage is called. Null or blank means the environment's name.</param>
    public DesignBox Add(
        DesignEnvironment environment,
        IEnumerable<string>? slots = null,
        IEnumerable<DesignBox>? after = null,
        string? name = null)
    {
        if (BoxOf(environment.Id) is { } existing)
            return existing;

        var box = new DesignBox
        {
            EnvironmentId = environment.Id,
            EnvironmentName = environment.Name,
            Name = string.IsNullOrWhiteSpace(name) ? null : name.Trim(),
            Slots = [.. (slots ?? Nameable(environment)).Distinct(StringComparer.Ordinal)]
        };

        box.After.AddRange(after ?? DefaultAfter(environment));
        Boxes.Add(box);

        Rekey(box);
        _stageOrders[environment.Id] = environment.StageOrder;
        return box;
    }

    /// <summary>
    /// The stages a new environment runs after unless told otherwise: those of the nearest earlier stage in
    /// promotion order. None when nothing earlier is designed, which makes it an entry.
    /// </summary>
    public IReadOnlyList<DesignBox> DefaultAfter(DesignEnvironment environment)
    {
        var earlier = Boxes
            .Select(box => (Box: box, Order: StageOrderOf(box)))
            .Where(entry => entry.Order < environment.StageOrder)
            .ToList();

        if (earlier.Count == 0)
            return [];

        var nearest = earlier.Max(entry => entry.Order);
        return [.. earlier.Where(entry => entry.Order == nearest).Select(entry => entry.Box)];
    }

    private int StageOrderOf(DesignBox box) => _stageOrders.GetValueOrDefault(box.EnvironmentId, int.MaxValue);

    /// <summary>
    /// Takes a stage out. Stages that ran after it run after what it ran after instead, so the pipeline stays
    /// joined up rather than splitting where it was.
    /// </summary>
    public void Remove(DesignBox box)
    {
        Boxes.Remove(box);

        foreach (var other in Boxes.Where(other => other.After.Remove(box)))
        {
            foreach (var before in box.After.Where(before => !other.After.Contains(before)))
                other.After.Add(before);
        }
    }

    public void Remove(Guid environmentId)
    {
        if (BoxOf(environmentId) is { } box)
            Remove(box);
    }

    /// <summary>The stages a stage may run after: any but itself and those that run after it already.</summary>
    public IReadOnlyList<DesignBox> CanRunAfter(DesignBox box)
    {
        var downstream = Downstream(box);
        return [.. Boxes.Where(candidate => candidate != box && !downstream.Contains(candidate))];
    }

    private HashSet<DesignBox> Downstream(DesignBox box)
    {
        var found = new HashSet<DesignBox>();
        var frontier = new Queue<DesignBox>([box]);

        while (frontier.Count > 0)
        {
            var current = frontier.Dequeue();

            foreach (var next in Boxes.Where(candidate => candidate.After.Contains(current) && found.Add(candidate)))
                frontier.Enqueue(next);
        }

        return found;
    }

    /// <summary>
    /// Sets what a stage runs after. A stage that would run after itself, directly or not, is left out: a release
    /// moves forward.
    /// </summary>
    public void SetAfter(DesignBox box, IEnumerable<DesignBox> after)
    {
        var allowed = CanRunAfter(box);

        box.After.Clear();
        box.After.AddRange(after.Distinct().Where(allowed.Contains));
    }

    /// <summary>
    /// Sets the slots of the environment that a stage runs in. A stage with an order of its own keeps it: a removed
    /// slot leaves its round, and an added one goes into a last round of its own (<see cref="SlotOrder.Fit"/>).
    /// </summary>
    public void SetSlots(DesignBox box, IEnumerable<string> slots)
    {
        box.Slots = [.. slots.Distinct(StringComparer.Ordinal)];

        if (box.Rounds is { } rounds)
            box.Rounds = SlotOrder.Fit(rounds, box.Slots);
    }

    /// <summary>Sets a stage's own order, fitted to its slots; null follows the environment's order.</summary>
    public void SetRounds(DesignBox box, IEnumerable<IEnumerable<string>>? rounds) =>
        box.Rounds = rounds is null ? null : SlotOrder.Fit(rounds, box.Slots);

    /// <summary>Whether a stage is entered straight after release, running after nothing.</summary>
    public bool IsEntry(DesignBox box) => box.After.Count == 0;

    /// <summary>Names a stage, and keys it after its name. Blank goes back to the environment's name.</summary>
    public void Rename(DesignBox box, string? name)
    {
        box.Name = string.IsNullOrWhiteSpace(name) || string.Equals(name.Trim(), box.EnvironmentName, StringComparison.Ordinal)
            ? null
            : name.Trim();

        box.KeyAsWritten = false;
        Rekey(box);
    }

    /// <summary>
    /// Keys a stage from its name by the designer's scheme, unless it keeps the key it was read with.
    /// </summary>
    private static void Rekey(DesignBox box)
    {
        if (!box.KeyAsWritten)
            box.Key = KeyFor(box.Title);
    }

    /// <summary>
    /// The name of a stage read back from a graph. It is its environment's name if the key is made from that, or the
    /// key itself if the scheme makes the key from it. Otherwise it is its environment's name, and the key is kept as
    /// written.
    /// </summary>
    private static void NameFromKey(DesignBox box)
    {
        if (box.Key == KeyFor(box.EnvironmentName))
            (box.Name, box.KeyAsWritten) = (null, false);
        else if (box.Key == KeyFor(box.Key))
            (box.Name, box.KeyAsWritten) = (box.Key, false);
        else
            (box.Name, box.KeyAsWritten) = (null, true);
    }

    /// <summary>The slot state that means a slot is being emptied, written as the domain serialises it.</summary>
    public const string DrainingState = "Draining";

    /// <summary>Slots a new version may usefully name: every declared slot the environment is not draining.</summary>
    public static IEnumerable<string> Nameable(DesignEnvironment environment) =>
        environment.Slots
            .Where(slot => !string.Equals(slot.State, DrainingState, StringComparison.Ordinal))
            .Select(slot => slot.Name);

    /// <summary>
    /// A readable key for a stage from its name, by the suggester's scheme: <c>northwind/prod</c> is
    /// <c>northwind-prod</c>.
    /// </summary>
    public static string KeyFor(string name) =>
        new string([.. name.Select(character =>
            char.IsLetterOrDigit(character) || character is '-' ? char.ToLowerInvariant(character) : '-')])
        .Trim('-');

    // ── Reading back ──

    /// <summary>The arrangement a stored intent and graph describe, or null when stages cannot draw it.</summary>
    /// <remarks>
    /// A graph that the stages cannot draw is not redrawn (ADR005). A graph written through the API may enter an
    /// environment the intent does not name, or state edges the stages would not. The test is to derive the edges back
    /// from the stages and compare. When it fails, the caller shows the graph as it is rather than rewriting it on the
    /// next save.
    /// <para>
    /// With no graph, the stages come from the intent and the design follows no path.
    /// </para>
    /// </remarks>
    public static DeliveryDesign? Read(
        IEnumerable<DesignStage> stages,
        IReadOnlyList<DesignEnvironment> environments,
        IReadOnlyList<DesignIntent> intent,
        IReadOnlyList<StoredNode>? nodes,
        IReadOnlyList<StoredEdge>? edges)
    {
        var design = new DeliveryDesign(stages);

        if (nodes is not { Count: > 0 })
        {
            foreach (var entry in intent.OrderBy(entry =>
                         environments.FirstOrDefault(candidate => candidate.Id == entry.EnvironmentId)?.StageOrder ?? int.MaxValue))
            {
                if (environments.FirstOrDefault(candidate => candidate.Id == entry.EnvironmentId) is not { } environment)
                    return null;

                design.SetRounds(design.Add(environment, entry.SlotNames), entry.Rounds);
            }

            return SameIntent(design.Intent(), intent) ? design : null;
        }

        design.HasPath = true;
        edges ??= [];

        // A stage per node: each names an environment, once, and runs in the slots the intent names there.
        foreach (var node in nodes)
        {
            if (environments.FirstOrDefault(candidate => candidate.Id == node.EnvironmentId) is not { } environment
                || design.BoxOf(environment.Id) is not null)
            {
                return null;
            }

            var stored = intent.FirstOrDefault(entry => entry.EnvironmentId == environment.Id);
            var box = new DesignBox
            {
                EnvironmentId = environment.Id,
                EnvironmentName = environment.Name,
                Key = node.Key,
                Slots = [.. stored?.SlotNames ?? []]
            };

            design.SetRounds(box, stored?.Rounds);
            design._stageOrders[environment.Id] = environment.StageOrder;
            NameFromKey(box);
            design.Boxes.Add(box);
        }

        foreach (var box in design.Boxes)
        {
            var froms = edges.Where(edge => string.Equals(edge.To, box.Key, StringComparison.Ordinal)).Select(edge => edge.From).ToList();

            // Entered straight after release, or from other stages: never both.
            if (froms.Count == 0 || (froms.Any(from => from is null) && froms.Count != 1))
                return null;

            foreach (var from in froms.OfType<string>())
            {
                if (design.Boxes.FirstOrDefault(other => other != box && other.Key == from) is not { } before)
                    return null;

                box.After.Add(before);
            }
        }

        if (!SameEdges(design.Edges(), edges) || !SameIntent(design.Intent(), intent))
            return null;

        return design;
    }

    private static bool SameEdges(IReadOnlyList<DesignEdge> derived, IReadOnlyList<StoredEdge> stored) =>
        derived.Count == stored.Count
        && derived.Select(Signature).Order(StringComparer.Ordinal)
            .SequenceEqual(stored.Select(edge => Signature(new DesignEdge(edge.From, edge.To)))
                .Order(StringComparer.Ordinal));

    private static string Signature(DesignEdge edge) => $"{edge.From}>{edge.To}";

    private static bool SameIntent(IReadOnlyList<DesignIntent> derived, IReadOnlyList<DesignIntent> stored) =>
        derived.Count == stored.Count
        && derived.All(entry => stored.FirstOrDefault(candidate => candidate.EnvironmentId == entry.EnvironmentId) is { } other
                                && entry.SlotNames.Order(StringComparer.Ordinal)
                                    .SequenceEqual(other.SlotNames.Order(StringComparer.Ordinal), StringComparer.Ordinal));
}
