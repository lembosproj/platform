using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;

/// <summary>
/// One environment on a release's path. The release enters it once, deploys to every slot its version places there,
/// and leaves it before the nodes after it are entered (ADR015).
/// </summary>
public sealed class ReleaseNode : ValueObject
{
    /// <summary>
    /// A stable name, such as <c>prod-eu-north</c>. A name rather than an id, so a later version that adds a node does
    /// not renumber the promotions already recorded against the others.
    /// </summary>
    public string Key { get; private set; } = null!;

    public EntityRef EnvironmentRef { get; private set; } = null!;

    // EF Core
    private ReleaseNode() { }

    public ReleaseNode(string key, EntityRef environmentRef)
    {
        if (string.IsNullOrWhiteSpace(key))
            throw new OrchestratorDomainException("A release node needs a key.");
        if (environmentRef is null || environmentRef.Type != DeliveryEntityTypes.Environment)
            throw new OrchestratorDomainException("A release node must name an environment.");

        Key = key.Trim().ToLowerInvariant();
        EnvironmentRef = environmentRef;
    }

    public override string ToString() => Key;

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Key;
        yield return EnvironmentRef;
    }
}

/// <summary>
/// One step of the path: a node entered once the one before it is reached, or an entry point. An edge holds only the
/// order. Who has to agree is promotion-time policy's (ADR006, ADR015).
/// </summary>
public sealed class ReleaseEdge : ValueObject
{
    /// <summary>The node this advances from. Null for an entry point, where a release enters the graph.</summary>
    public string? FromKey { get; private set; }

    public string ToKey { get; private set; } = null!;

    // EF Core
    private ReleaseEdge() { }

    public ReleaseEdge(string? fromKey, string toKey)
    {
        if (string.IsNullOrWhiteSpace(toKey))
            throw new OrchestratorDomainException("A release edge needs somewhere to go.");

        FromKey = string.IsNullOrWhiteSpace(fromKey) ? null : fromKey.Trim().ToLowerInvariant();
        ToKey = toKey.Trim().ToLowerInvariant();

        if (FromKey == ToKey)
            throw new OrchestratorDomainException($"Edge '{ToKey}' advances to itself.");
    }

    public override string ToString() => $"{FromKey ?? "·"}→{ToKey}";

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return FromKey;
        yield return ToKey;
    }
}

/// <summary>
/// The path a version's releases walk, as a graph of environments: <c>dev → test → staging → prod-eu-north →
/// prod-eu-west</c>. Frozen on the spec version (see ADR015).
/// </summary>
public sealed class ReleaseGraph : ValueObject
{
    private readonly List<ReleaseNode> _nodes = [];
    private readonly List<ReleaseEdge> _edges = [];

    public IReadOnlyList<ReleaseNode> Nodes => _nodes.AsReadOnly();
    public IReadOnlyList<ReleaseEdge> Edges => _edges.AsReadOnly();

    // EF Core
    private ReleaseGraph() { }

    public ReleaseGraph(IEnumerable<ReleaseNode> nodes, IEnumerable<ReleaseEdge> edges)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(edges);

        _nodes.AddRange(nodes.Where(node => node is not null));
        _edges.AddRange(edges.Where(edge => edge is not null));

        if (_nodes.Count == 0)
        {
            throw new OrchestratorDomainException(
                "A release graph needs at least one node. A version that walks nowhere carries no "
                + "graph at all rather than an empty one.");
        }

        var duplicate = _nodes
            .GroupBy(node => node.Key, StringComparer.Ordinal)
            .FirstOrDefault(group => group.Count() > 1);

        if (duplicate is not null)
        {
            throw new OrchestratorDomainException(
                $"Release node key '{duplicate.Key}' is used twice. A key is how a promotion names "
                + "where it happened, so two nodes sharing one would make the record ambiguous.");
        }

        var shared = _nodes
            .GroupBy(node => node.EnvironmentRef)
            .FirstOrDefault(group => group.Count() > 1);

        if (shared is not null)
        {
            throw new OrchestratorDomainException(
                $"Release nodes {string.Join(" and ", shared.Select(node => $"'{node.Key}'"))} name the same environment. "
                + "A release enters an environment once and deploys to its slots there, in the order the stage sets.");
        }

        var keys = _nodes.Select(node => node.Key).ToHashSet(StringComparer.Ordinal);

        foreach (var edge in _edges)
        {
            if (edge.FromKey is { } from && !keys.Contains(from))
                throw new OrchestratorDomainException($"Edge from '{from}' names no node in this graph.");

            if (!keys.Contains(edge.ToKey))
                throw new OrchestratorDomainException($"Edge to '{edge.ToKey}' names no node in this graph.");
        }

        EnsureAcyclic();
        EnsureReachable(keys);
    }

    /// <summary>Where a release enters: the nodes an entry edge points at.</summary>
    public IReadOnlyList<ReleaseNode> EntryNodes =>
    [
        .. _nodes.Where(node => _edges.Any(edge => edge.FromKey is null && edge.ToKey == node.Key))
    ];

    public IReadOnlyList<ReleaseEdge> EdgesFrom(string key) =>
        [.. _edges.Where(edge => string.Equals(edge.FromKey, key, StringComparison.Ordinal))];

    public ReleaseNode? FindNode(string key) =>
        _nodes.FirstOrDefault(node => string.Equals(node.Key, key, StringComparison.Ordinal));

    private void EnsureAcyclic()
    {
        var outgoing = _edges
            .Where(edge => edge.FromKey is not null)
            .GroupBy(edge => edge.FromKey!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Select(edge => edge.ToKey).ToList(),
                StringComparer.Ordinal);

        var visiting = new HashSet<string>(StringComparer.Ordinal);
        var settled = new HashSet<string>(StringComparer.Ordinal);

        foreach (var node in _nodes)
            Walk(node.Key);

        void Walk(string key)
        {
            if (settled.Contains(key))
                return;

            if (!visiting.Add(key))
            {
                throw new OrchestratorDomainException(
                    $"Release graph has a cycle through '{key}'. A release moves toward production, "
                    + "and a loop would make where it has been unanswerable.");
            }

            foreach (var next in outgoing.GetValueOrDefault(key, []))
                Walk(next);

            visiting.Remove(key);
            settled.Add(key);
        }
    }

    private void EnsureReachable(HashSet<string> keys)
    {
        var reachable = _edges
            .Where(edge => edge.FromKey is null)
            .Select(edge => edge.ToKey)
            .ToHashSet(StringComparer.Ordinal);

        if (reachable.Count == 0)
        {
            throw new OrchestratorDomainException(
                "A release graph needs an entry point — an edge with no source. Without one nothing "
                + "can enter it, and every node is unreachable.");
        }

        var grew = true;

        while (grew)
        {
            grew = false;

            foreach (var edge in _edges.Where(edge => edge.FromKey is not null))
            {
                if (reachable.Contains(edge.FromKey!) && reachable.Add(edge.ToKey))
                    grew = true;
            }
        }

        var stranded = keys.Except(reachable, StringComparer.Ordinal).ToList();

        if (stranded.Count > 0)
        {
            throw new OrchestratorDomainException(
                $"Release node(s) {string.Join(", ", stranded.Order(StringComparer.Ordinal))} cannot be "
                + "reached from any entry point, so nothing could ever be promoted into them.");
        }
    }

    public override string ToString() => string.Join("; ", _edges.Select(edge => edge.ToString()));

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        foreach (var node in _nodes.OrderBy(node => node.Key, StringComparer.Ordinal))
            yield return node;

        foreach (var edge in _edges.OrderBy(edge => edge.ToString(), StringComparer.Ordinal))
            yield return edge;
    }
}
