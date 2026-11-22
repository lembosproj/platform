using Lembos.Core;
using Lembos.Orchestrator.Application.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

namespace Lembos.Orchestrator.Application.Infrastructure.Blueprints;

// ── Read models ──
//
// A value's expression and the references it reads, as an interface each with a type per case (ADR003, ADR009). A
// reader asks for a case's fields with a fragment, so a field one case lacks is never offered as null on another.

/// <summary>
/// How one value is expressed: written out, read from a reference, interpolated, derived, or a secret. Read it with a
/// fragment per case.
/// </summary>
/// <param name="Written">
/// The expression as an author writes it — <c>3</c>, <c>artifact.tag</c>, <c>{{ component.name }}.example.com</c>,
/// <c>derived:slotDimensions</c>, <c>secret:kv/db#password</c>.
/// </param>
public abstract record ValueExpressionModel(string Written);

/// <param name="Json">The value as JSON text, exactly as it was written.</param>
public sealed record LiteralExpressionModel(string Written, string Json) : ValueExpressionModel(Written);

public sealed record ReferenceExpressionModel(string Written, ValueReferenceModel Reference) : ValueExpressionModel(Written);

/// <param name="Text">The string with its placeholders. Each placeholder is a reference in <c>{{ }}</c>.</param>
public sealed record TemplateExpressionModel(string Written, string Text) : ValueExpressionModel(Written);

/// <param name="Name">A derivation the platform performs — <c>slotDimensions</c>.</param>
public sealed record DerivationExpressionModel(string Written, string Name) : ValueExpressionModel(Written);

public sealed record SecretExpressionModel(string Written, SecretReferenceDto Secret) : ValueExpressionModel(Written);

/// <summary>
/// A read from one scope. It names what it reads in the terms that scope uses. Read it with a fragment per scope.
/// </summary>
/// <param name="Written">
/// The reference as an author writes it — <c>artifact.tag</c>, <c>environment.outputs.tier</c>.
/// </param>
public abstract record ValueReferenceModel(string Written);

/// <summary>An output of a catalogue entry — a component or a resource.</summary>
/// <param name="EntryType">The entry's type: <c>component</c> or <c>resource</c>.</param>
/// <param name="Output">The output key the entry publishes.</param>
public sealed record DependencyReferenceModel(string Written, string EntryType, Guid EntryId, string Output)
    : ValueReferenceModel(Written);

/// <param name="Name">The artifact's field: <c>repository</c>, <c>tag</c>, <c>digest</c> or <c>type</c>.</param>
public sealed record ArtifactReferenceModel(string Written, string Name) : ValueReferenceModel(Written);

/// <param name="Name">The context's name under its own root — <c>component.name</c>, <c>environment.stage</c>.</param>
public sealed record ContextReferenceModel(string Written, string Name) : ValueReferenceModel(Written);

/// <param name="Name">The environment's output, without its <c>environment.outputs.</c> root.</param>
public sealed record EnvironmentOutputReferenceModel(string Written, string Name) : ValueReferenceModel(Written);

/// <param name="Name">What the level produced, without its <c>outputs.</c> root.</param>
public sealed record LevelOutputReferenceModel(string Written, string Name) : ValueReferenceModel(Written);

/// <param name="Path">A dotted path into the resolved inputs, without its <c>values.</c> root.</param>
public sealed record ResolvedInputReferenceModel(string Written, string Path) : ValueReferenceModel(Written);

/// <summary>Maps a value's expression and its references to their read models.</summary>
/// <remarks>
/// Shared because the spec queries map values in this layer, and the read stores map them in the layer below.
/// </remarks>
public static class ValueExpressionProjection
{
    public static ValueExpressionModel Model(ValueExpression expression) => expression switch
    {
        LiteralExpression literal => new LiteralExpressionModel(literal.ToString(), literal.Json),
        ReferenceExpression reference => new ReferenceExpressionModel(reference.ToString(), Model(reference.Reference)),
        TemplateExpression template => new TemplateExpressionModel(template.ToString(), template.Text),
        DerivationExpression derivation => new DerivationExpressionModel(derivation.ToString(), derivation.Name),
        SecretExpression { Secret: var secret } => new SecretExpressionModel(
            expression.ToString(), new SecretReferenceDto(secret.VaultPath, secret.Key, secret.VaultVersion)),
        _ => throw new InvalidOperationException($"No read model for {Article.Before(expression.Type)} expression.")
    };

    public static ValueReferenceModel Model(ValueReference reference) => reference switch
    {
        DependencyReference dependency => new DependencyReferenceModel(
            dependency.ToString(), dependency.Entry.Type, dependency.Entry.Id, dependency.Output),
        ArtifactReference artifact => new ArtifactReferenceModel(artifact.ToString(), artifact.Name),
        ContextReference context => new ContextReferenceModel(context.ToString(), context.Name),
        EnvironmentOutputReference output => new EnvironmentOutputReferenceModel(output.ToString(), output.Name),
        LevelOutputReference output => new LevelOutputReferenceModel(output.ToString(), output.Name),
        ResolvedInputReference input => new ResolvedInputReferenceModel(input.ToString(), input.Path),
        _ => throw new InvalidOperationException($"No read model for {Article.Before(reference.Type)} reference.")
    };
}
