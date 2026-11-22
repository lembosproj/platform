using System.Text.Json;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

/// <summary>
/// How one value is given: written out, read from somewhere, references interpolated into a string, a projection the
/// platform performs, or a secret the module mounts. One record per <see cref="ValueExpressionType"/> (ADR003).
/// </summary>
/// <remarks>
/// A spec author, an environment author and the blueprint's own answer use the same grammar (see ADR014). Each case
/// checks its own rules when it is made and when it is read back. Its holder names what it is for in a refusal
/// (<see cref="RefusalWording"/>): <see cref="InputValue"/> a property, <see cref="InputBinding"/> a member path.
/// </remarks>
public abstract record ValueExpression : PolymorphicValueObject<ValueExpressionType>
{
    private protected ValueExpression() { }

    /// <summary>
    /// Every reference it reads: the one a reference names, or the holes of a template or of a secret's vault path. The
    /// impact index and the compatibility checks are built from it.
    /// </summary>
    public abstract IReadOnlyList<ValueReference> Reads { get; }
}

/// <summary>A value written out, as JSON.</summary>
public sealed record LiteralExpression : ValueExpression
{
    public LiteralExpression(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            throw new OrchestratorDomainException("A literal cannot be empty.");

        try
        {
            using var _ = JsonDocument.Parse(json);
        }
        catch (JsonException error)
        {
            throw new OrchestratorDomainException($"The literal is not JSON — {error.Message}");
        }

        Json = json;
    }

    public string Json { get; }

    public override ValueExpressionType Type => ValueExpressionType.Literal;

    public override IReadOnlyList<ValueReference> Reads => [];

    public override string ToString() => Json;
}

/// <summary>A read from a declared scope.</summary>
public sealed record ReferenceExpression : ValueExpression
{
    public ReferenceExpression(ValueReference reference) =>
        Reference = reference ?? throw new OrchestratorDomainException("A reference value names what it reads.");

    public ValueReference Reference { get; }

    public override ValueExpressionType Type => ValueExpressionType.Reference;

    public override IReadOnlyList<ValueReference> Reads => [Reference];

    public override string ToString() => Reference.ToString();
}

/// <summary>
/// References interpolated into a string, such as a hostname or a bucket name. Substitution only: no conditionals, no
/// loops, no functions. Each hole must be a valid reference on its own, because the check is worth nothing if it does
/// not cover every hole.
/// </summary>
public sealed record TemplateExpression : ValueExpression
{
    public TemplateExpression(string text)
    {
        if (!ValueVocabulary.TryReadTemplateHoles(text, out var holes, out var error))
            throw new OrchestratorDomainException(RefusalWording.Sentence(error));

        if (holes.Count == 0)
        {
            throw new OrchestratorDomainException(
                $"Template '{text}' interpolates nothing. A value written out in full is a literal.");
        }

        Text = text;
    }

    public string Text { get; }

    public override ValueExpressionType Type => ValueExpressionType.Template;

    // Read again rather than kept: a record compares what it holds, and two lists of the same holes are not equal.
    public override IReadOnlyList<ValueReference> Reads =>
        ValueVocabulary.TryReadTemplateHoles(Text, out var holes, out _) ? holes : [];

    public override string ToString() => Text;
}

/// <summary>
/// A named projection the platform performs, from <see cref="ValueVocabulary.Derivations"/>. The blueprint says that
/// the platform computes this field, and how, so that it is not known only to a workflow.
/// </summary>
public sealed record DerivationExpression : ValueExpression
{
    public DerivationExpression(string name) =>
        Name = ValueVocabulary.IsDerivation(name)
            ? name
            : throw new OrchestratorDomainException(
                $"'{name}' is not a derivation the platform performs. "
                + $"Available: {string.Join(", ", ValueVocabulary.Derivations)}.");

    public string Name { get; }

    public override ValueExpressionType Type => ValueExpressionType.Derivation;

    public override IReadOnlyList<ValueReference> Reads => [];

    public override string ToString() => $"derived:{Name}";
}

/// <summary>
/// A pointer into a vault. It resolves to a reference the module mounts, never to the value (ADR014). Its vault path
/// may interpolate the vocabulary, so one value can name a secret per environment.
/// </summary>
public sealed record SecretExpression : ValueExpression
{
    public SecretExpression(SecretReference secret)
    {
        Secret = secret ?? throw new OrchestratorDomainException("A secret value names where the secret lives.");

        if (!ValueVocabulary.TryReadTemplateHoles(secret.VaultPath, out _, out var error))
            throw new OrchestratorDomainException(RefusalWording.Sentence($"in the vault path, {error}"));
    }

    public SecretReference Secret { get; }

    public override ValueExpressionType Type => ValueExpressionType.Secret;

    public override IReadOnlyList<ValueReference> Reads =>
        ValueVocabulary.TryReadTemplateHoles(Secret.VaultPath, out var holes, out _) ? holes : [];

    public override string ToString() => $"secret:{Secret}";
}
