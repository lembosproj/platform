using Lembos.Orchestrator.GraphQL.Client;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Platform.Policies.Dialogs;

/// <summary>
/// What every type of rule's fields component takes: the draft it edits, and the fact the rule is on.
/// </summary>
public abstract class PolicyRuleFieldsBase<TDraft> : ComponentBase where TDraft : PolicyRuleDraft
{
    private static readonly IReadOnlyList<string> Booleans = ["true", "false"];

    [Parameter, EditorRequired] public TDraft Draft { get; set; } = null!;

    /// <summary>The fact the rule is on, as the platform lists it. Null until one is chosen.</summary>
    [Parameter] public IListPolicyFacts_PolicyFacts? Fact { get; set; }

    /// <summary>
    /// The values that the fact can be supplied with, when they are a closed set, or true and false for a boolean. The
    /// reader chooses from them rather than typing a value.
    /// </summary>
    protected IReadOnlyList<string>? Allowed =>
        Fact?.AllowedValues is { Count: > 0 } allowed ? allowed
        : Fact?.ValueType == PolicyFactValueType.Boolean ? Booleans
        : null;

    /// <summary>
    /// Whether the fact is supplied as several values. A rule then holds when any of the values meets it.
    /// </summary>
    protected bool IsSet => Fact?.IsSet ?? false;

    protected string? SetHelp => IsSet ? "The fact holds several values; the rule holds where any of them does." : null;
}
