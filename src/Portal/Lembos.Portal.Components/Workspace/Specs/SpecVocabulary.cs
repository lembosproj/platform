using Lembos.Core;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared.Contract;
using Lembos.Portal.Components.Shared.Values;

namespace Lembos.Portal.Components.Workspace.Specs;

/// <summary>How a spec version's parts read on the page, whether it is a component's or a resource's.</summary>
public static class SpecVocabulary
{
    /// <summary>
    /// One supplied value, as its author wrote it. A reference renders in the form it was written —
    /// <c>from:resource:…:connection_string</c> — because that is what an author reads back, even though it is
    /// stored in parts.
    /// </summary>
    public static string Describe(IInputValueFields value) => value.Expression.Written;

    /// <summary>A stored value, as it was read, turned into an input, so that saving keeps it.</summary>
    public static InputValueInput Input(IInputValueFields value) => value.ToInput();

    /// <summary>A layer's values as one JSON object by input name, as the contract tree reads them.</summary>
    public static string? SuppliedJson(IReadOnlyList<IInputValueFields> values) =>
        SuppliedValues.Json(values);

    /// <summary>
    /// One placement in a line: the environment and the exact slots, a place rather than a rule for one.
    /// </summary>
    public static string Placement(ISpecPlacementFields entry, Func<Guid, string?> environmentName) =>
        $"{environmentName(entry.EnvironmentId) ?? "one environment"} · {string.Join(", ", entry.SlotNames)}";

    /// <summary>
    /// What may be done to a resource's realisation that the version stops naming, in one sentence. It is protected
    /// unless the version says otherwise, which is what a version that says nothing means.
    /// </summary>
    public static string Retention(ISpecRetentionFields? retention) =>
        retention switch
        {
            null or { DeletionProtected: true } => "Deletion-protected: it cannot be torn down",
            _ => "May be torn down"
                 + (retention.OrphanGrace is { } grace ? $" after {Article.Before(Duration(grace))} grace" : " at once")
                 + (retention.SnapshotBeforeDecommission ? ", snapshot first" : "")
        };

    private static string Duration(TimeSpan grace) =>
        grace.TotalDays >= 1 ? $"{grace.TotalDays:0.#}-day"
        : grace.TotalHours >= 1 ? $"{grace.TotalHours:0.#}-hour"
        : $"{grace.TotalMinutes:0}-minute";
}
