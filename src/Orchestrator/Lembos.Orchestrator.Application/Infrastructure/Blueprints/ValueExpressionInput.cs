using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Infrastructure.Blueprints;

// ── Inputs ──
//
// A value's expression on the way in: an object with exactly one member set, named for its case — `{ template: "…" }`.
// The schema says so with @oneOf, configured in the GraphQL project because this layer references no transport; the
// mapping below refuses any other count as well, for a caller that is not GraphQL.

/// <summary>How one value is expressed. Exactly one member is set.</summary>
/// <param name="Literal">The value as JSON text — <c>3</c>, <c>"small"</c>, <c>{"enabled":true}</c>.</param>
/// <param name="Template">A string with placeholders. Each placeholder is a reference in <c>{{ }}</c>.</param>
/// <param name="Derivation">A derivation the platform performs — <c>slotDimensions</c>.</param>
public sealed record ValueExpressionInput(
    string? Literal = null,
    ValueReferenceInput? Reference = null,
    string? Template = null,
    string? Derivation = null,
    SecretReferenceDto? Secret = null);

/// <summary>A read. Exactly one member is set, named for the scope it reads.</summary>
/// <param name="Artifact">A field of the artifact a release deploys — <c>tag</c>, <c>digest</c>.</param>
/// <param name="Context">
/// A name of the resolution context under its own root — <c>component.name</c>, <c>environment.stage</c>. For a
/// chart's output it can also be what the chart was installed as: <c>release.name</c>, <c>release.namespace</c>.
/// </param>
/// <param name="EnvironmentOutput">An output the environment publishes — <c>tier</c>.</param>
/// <param name="ResolvedInput">
/// For a chart's output only. A dotted path into the values the chart was given — <c>ingress.host</c>.
/// </param>
public sealed record ValueReferenceInput(
    DependencyReferenceInput? Dependency = null,
    string? Artifact = null,
    string? Context = null,
    string? EnvironmentOutput = null,
    string? ResolvedInput = null);

/// <summary>
/// An output of a catalogue entry, named by the entry's type and id. An author picks it and never types it.
/// </summary>
/// <param name="EntryType"><c>component</c> or <c>resource</c>.</param>
public sealed record DependencyReferenceInput(string EntryType, Guid EntryId, string Output);

/// <summary>A value an author supplies for a blueprint input, or a dotted path within one.</summary>
public sealed record InputValueInput(string Name, ValueExpressionInput Expression);

/// <summary>
/// What a blueprint answers at one member path of an input, the side that supplies that member, or both.
/// </summary>
/// <param name="Path">The member's dotted path, relative to the input. Empty for the input itself.</param>
/// <param name="Provider">
/// An <c>InputProvider</c>: <c>Spec</c> or <c>Environment</c>, or null when nobody may supply it. With an answer, the
/// answer is a default that this side may change. Without an answer, this side must give a value.
/// </param>
public sealed record InputBindingInput(string Path, [property: AcceptedValues(typeof(InputProvider))] string? Provider = null, ValueExpressionInput? Expression = null);

/// <summary>
/// Maps an expression from the wire into the domain, through its holder's own factories. So a value refused here is
/// refused for the same reason, and in the same words, as one made by any other route.
/// </summary>
internal static class ValueExpressionMapping
{
    internal static InputValue ToInputValue(InputValueInput value)
    {
        var subject = $"'{value.Name}'";

        return One(value.Expression, subject) switch
        {
            { Literal: { } json } => InputValue.Literal(value.Name, json),
            { Reference: { } reference } => InputValue.From(value.Name, ToReference(reference, subject)),
            { Template: { } template } => InputValue.FromTemplate(value.Name, template),
            { Derivation: { } derivation } => InputValue.FromDerivation(value.Name, derivation.Trim()),
            { Secret: { } secret } => InputValue.FromSecret(value.Name, SpecVersionInputMapping.ToSecretReference(secret)),
            _ => throw new InvalidOperationException("One member is set; it was counted.")
        };
    }

    /// <summary>The binding that answers <paramref name="path"/> with <paramref name="expression"/>.</summary>
    internal static InputBinding ToAnsweredBinding(string path, ValueExpressionInput expression)
    {
        var subject = path.Length == 0 ? "The input's value" : $"'{path}'";

        return One(expression, subject) switch
        {
            { Literal: { } json } => InputBinding.Literal(path, json),
            { Reference: { } reference } => new InputBinding(path, new ReferenceExpression(ToReference(reference, subject))),
            { Template: { } template } => InputBinding.FromTemplate(path, template),
            { Derivation: { } derivation } => InputBinding.FromDerivation(path, derivation.Trim()),
            { Secret: { } secret } => InputBinding.FromSecret(path, SpecVersionInputMapping.ToSecretReference(secret)),
            _ => throw new InvalidOperationException("One member is set; it was counted.")
        };
    }

    private static ValueExpressionInput One(ValueExpressionInput? expression, string subject)
    {
        var given = expression is null
            ? 0
            : new object?[] { expression.Literal, expression.Reference, expression.Template, expression.Derivation, expression.Secret }
                .Count(member => member is not null);

        return given == 1
            ? expression!
            : throw new OrchestratorDomainException(
                $"{subject} is said one way — literal, reference, template, derivation or secret — and "
                + $"{(given == 0 ? "none was given" : $"{given} were given")}.");
    }

    /// <summary>
    /// The reference that the one set member names, checked against the vocabulary. When <paramref name="forOutput"/>
    /// is true, it is checked against the output vocabulary. A name that resolves to another scope, such as
    /// <c>artifact.tag</c> sent as a context name, is refused. The refusal names the member it belongs under.
    /// </summary>
    internal static ValueReference ToReference(ValueReferenceInput reference, string subject, bool forOutput = false)
    {
        var given = new object?[]
            {
                reference.Dependency, reference.Artifact, reference.Context, reference.EnvironmentOutput, reference.ResolvedInput
            }
            .Count(member => member is not null);

        if (given != 1)
        {
            throw new OrchestratorDomainException(
                $"{subject} reads one scope — dependency, artifact, context, environmentOutput or resolvedInput — and "
                + $"{(given == 0 ? "none was given" : $"{given} were given")}.");
        }

        if (reference.Dependency is { } dependency)
        {
            return forOutput
                ? throw new OrchestratorDomainException(
                    $"{subject} reads a dependency, and an output is read from what its own level was given or installed as.")
                : ValueReference.ToDependency(EntityRef.To(dependency.EntryType.Trim(), dependency.EntryId), dependency.Output);
        }

        ValueReference asked = reference switch
        {
            { Artifact: { } name } => new ArtifactReference(name),
            { Context: { } name } => new ContextReference(name),
            { ResolvedInput: { } path } => new ResolvedInputReference(path),
            _ => new EnvironmentOutputReference(reference.EnvironmentOutput!)
        };

        var resolves = forOutput
            ? ValueVocabulary.TryResolveOutputReference(asked.ToString(), out var resolved, out var error)
            : ValueVocabulary.TryResolveReference(asked.ToString(), out resolved, out error);

        if (!resolves)
            throw new OrchestratorDomainException($"{subject}: {error}");

        return resolved == asked
            ? resolved!
            : throw new OrchestratorDomainException(
                $"{subject}: {resolved} is not read under {MemberFor(asked)}. Send it under {MemberFor(resolved!)}.");
    }

    private static string MemberFor(ValueReference reference) => reference switch
    {
        DependencyReference => "dependency",
        ArtifactReference => "artifact",
        EnvironmentOutputReference => "environmentOutput",
        ResolvedInputReference => "resolvedInput",
        _ => "context"
    };
}
