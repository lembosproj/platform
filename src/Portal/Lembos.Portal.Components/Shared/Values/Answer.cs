using System.Text.Json;
using System.Text.Json.Nodes;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared.Contract;
using Lembos.Portal.Components.Shared.Schema;

namespace Lembos.Portal.Components.Shared.Values;

/// <summary>
/// How one place of a value is answered while it is edited, and the stored value it becomes. The place can keep the
/// value it already has, or take a value, a template, a dependency's output or a secret in a vault.
/// </summary>
/// <remarks>
/// Every builder (<see cref="AnswerField"/>, <see cref="ObjectAnswers"/>, <see cref="ListAnswers"/>,
/// <see cref="MapAnswers"/>) uses this one model. So a property, a list item's member and a map's entry are answered
/// the same way wherever a version's values are edited.
/// </remarks>
public sealed class Answer
{
    public const string Unset = "unset";
    public const string Value = "value";
    public const string Template = "template";
    public const string Dependency = "dependency";
    public const string Secret = "secret";

    public string Mode { get; set; } = Unset;
    public string? Json { get; set; }
    public string? Text { get; set; }

    /// <summary>The dependency the value is read from, as its <see cref="AnswerTarget.Key"/>.</summary>
    public string? Target { get; set; }

    public string? Output { get; set; }

    /// <summary>The key in the vault, for a secret; its path is <see cref="Text"/>.</summary>
    public string? SecretKey { get; set; }

    /// <summary>The version in the vault, for a secret. Null reads the current version.</summary>
    public string? SecretVersion { get; set; }

    public bool IsSet => Mode != Unset;

    public bool IsComplete => Mode switch
    {
        Value => !string.IsNullOrWhiteSpace(Json),
        Template => !string.IsNullOrWhiteSpace(Text),
        Dependency => Target is { Length: > 0 } && Output is { Length: > 0 },
        Secret => !string.IsNullOrWhiteSpace(Text) && !string.IsNullOrWhiteSpace(SecretKey),
        _ => true
    };

    public static Answer Of(IInputValueFields? value) => value?.Expression switch
    {
        IReferenceExpressionFields { Reference: IDependencyReferenceFields dependency } => new Answer
        {
            Mode = Dependency,
            Target = AnswerTarget.KeyOf(dependency.EntryType, dependency.EntryId),
            Output = dependency.Output
        },
        ITemplateExpressionFields template => new Answer { Mode = Template, Text = template.Text },
        ISecretExpressionFields { Secret: var secret } => new Answer
        {
            Mode = Secret,
            Text = secret.VaultPath,
            SecretKey = secret.Key,
            SecretVersion = secret.Version
        },
        ILiteralExpressionFields literal => new Answer { Mode = Value, Json = literal.Json },
        _ => new Answer()
    };

    public static Answer OfJson(JsonNode? node) =>
        node is null ? new Answer() : new Answer { Mode = Value, Json = node.ToJsonString() };

    /// <summary>The stored value this answer becomes under <paramref name="name"/>; null for one left unset.</summary>
    public InputValueInput? Written(string name)
    {
        switch (Mode)
        {
            case Dependency:
                var parts = Target!.Split(':', 2);
                return ValueExpressions.Value(name, new ValueExpressionInput
                {
                    Reference = ValueExpressions.Dependency(parts[0], Guid.Parse(parts[1]), Output!.Trim())
                });
            case Template:
                return ValueExpressions.Value(name, ValueExpressions.Template(Text!.Trim()));
            case Secret:
                return ValueExpressions.Value(name, ValueExpressions.Secret(Text!.Trim(), SecretKey!.Trim(), SecretVersion?.Trim()));
            case Value:
                return ValueExpressions.Value(name, ValueExpressions.Literal(Json!.Trim()));
            default:
                return null;
        }
    }

    /// <summary>The answer as one line, for where it is read rather than edited.</summary>
    public string Describe(IReadOnlyList<AnswerTarget> targets) => Mode switch
    {
        Value => Json ?? "",
        Template => Text ?? "",
        Dependency => $"{targets.FirstOrDefault(target => target.Key == Target)?.Label ?? "a dependency"} · {Output}",
        Secret => ContractPresentation.DescribeSecret(Text ?? "", SecretKey ?? "", SecretVersion),
        _ => ""
    };

    public static JsonNode? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            return JsonNode.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>A dependency a value may be read from, and what it publishes.</summary>
/// <param name="Outputs">The outputs it declares, with their types. Null where its blueprint declares none.</param>
/// <param name="OutputKeys">What it is known to publish where no types are declared.</param>
public sealed record AnswerTarget(string Key, string Label, IReadOnlyList<AnswerOutput>? Outputs, IReadOnlyList<string> OutputKeys)
{
    public static string KeyOf(string targetType, Guid targetId) => $"{targetType}:{targetId}";

    /// <summary>
    /// The outputs it publishes that can be used for a value of type <paramref name="wanted"/>. None where it declares
    /// no outputs, which leaves the author to name one.
    /// </summary>
    public IReadOnlyList<string> OutputsFor(string? wanted) =>
        Outputs is { Count: > 0 } outputs
            ? [.. outputs.Where(output => SchemaText.Fits(wanted, output.TypeSchema)).Select(output => output.Name)]
            : [];

    /// <summary>
    /// Whether it publishes an output that can be used for a value of type <paramref name="wanted"/>. A dependency is
    /// offered only when it does. One that declares no typed outputs promises nothing that could be checked, so it is
    /// not offered.
    /// </summary>
    public bool Offers(string? wanted) => OutputsFor(wanted).Count > 0;
}

public sealed record AnswerOutput(string Name, string? TypeSchema);

/// <summary>The value a place has while it is left unset, and where that value comes from.</summary>
public sealed record Standing(string? Json, string? Text, ValueSource? Source)
{
    public static readonly Standing Nothing = new(null, null, null);
}
