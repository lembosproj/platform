namespace Lembos.Portal.Components.Shared.Graphs;

/// <summary>One line on a <c>FlowCanvas</c>, between two boxes by their ids.</summary>
/// <param name="Tone">
/// How it is drawn: null for an ordinary edge, <c>done</c> for one a release has walked, <c>active</c> for one it is
/// walking now.
/// </param>
/// <param name="Label">
/// What the line means, written at its middle, such as "depends on" or "consumes". Null draws no label, because a
/// workflow's lines all mean "after", and the arrow already shows that.
/// </param>
public sealed record FlowEdge(string From, string To, string? Tone = null, string? Label = null);
