using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared.Values;

namespace Lembos.Portal.Components.Platform.Blueprints.Dialogs;

/// <summary>
/// Where one place in an input comes from, as a form holds it: the side that provides it, and what the blueprint
/// answers. The answer is a case of an expression, and its text.
/// </summary>
/// <remarks>
/// One text box and a shape, not five boxes. The server takes at most one answer. A form with five boxes would leave an
/// author to guess which of the filled boxes is sent. A secret's text is its vault path, and its key and version sit
/// beside it.
/// </remarks>
public sealed class BindingDraft
{
    public const string Literal = "literal";
    public const string Reference = "reference";
    public const string Template = "template";
    public const string Derived = "derived";
    public const string Secret = "secret";

    /// <summary>Answers nothing. It is the flat editor's empty cell, and it is never sent.</summary>
    public const string None = "none";

    public Guid Key { get; } = Guid.CreateVersion7();

    /// <summary>The member, relative to the input. Unused for an answer to the whole input.</summary>
    public string Path { get; set; } = string.Empty;

    public string Shape { get; set; } = Reference;

    public string Text { get; set; } = string.Empty;

    /// <summary>The key in the vault, for a secret.</summary>
    public string SecretKey { get; set; } = string.Empty;

    /// <summary>The vault's version, for a secret. When it is empty, the current version is read.</summary>
    public string SecretVersion { get; set; } = string.Empty;

    /// <summary>An <c>InputProvider</c>, or empty for nobody.</summary>
    public string Provider { get; set; } = string.Empty;

    public bool IsFilled =>
        Shape != None && !string.IsNullOrWhiteSpace(Text) && (Shape != Secret || !string.IsNullOrWhiteSpace(SecretKey));

    /// <summary>
    /// Whether the draft says anything: a side, an answer, or both. Nothing is sent for a draft that does not.
    /// </summary>
    public bool IsDeclared => Provider.Length > 0 || IsFilled;

    public static BindingDraft From(IInputBindingFields binding)
    {
        var draft = binding.Expression switch
        {
            ILiteralExpressionFields literal => new BindingDraft { Shape = Literal, Text = literal.Json },
            ITemplateExpressionFields template => new BindingDraft { Shape = Template, Text = template.Text },
            IDerivationExpressionFields derivation => new BindingDraft { Shape = Derived, Text = derivation.Name },
            IReferenceExpressionFields reference => new BindingDraft { Shape = Reference, Text = reference.Reference.Written },
            ISecretExpressionFields { Secret: var secret } => new BindingDraft
            {
                Shape = Secret,
                Text = secret.VaultPath,
                SecretKey = secret.Key,
                SecretVersion = secret.Version ?? string.Empty
            },
            _ => new BindingDraft { Shape = None }
        };

        draft.Path = binding.Path;
        draft.Provider = binding.Provider ?? string.Empty;
        return draft;
    }

    public InputBindingInput ToInput(string path)
    {
        var text = Text.Trim();
        var answers = IsFilled;

        return new InputBindingInput
        {
            Path = path,
            Expression = !answers
                ? null
                : Shape switch
                {
                    Literal => ValueExpressions.Literal(text),
                    Reference => new ValueExpressionInput { Reference = ValueExpressions.Read(text) },
                    Template => ValueExpressions.Template(text),
                    Derived => new ValueExpressionInput { Derivation = text },
                    Secret => ValueExpressions.Secret(text, SecretKey.Trim(), SecretVersion.Trim()),
                    _ => null
                },
            Provider = Provider.Length == 0 ? null : Provider
        };
    }
}
