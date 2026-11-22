using Lembos.Core;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Application.Infrastructure.Blueprints;

// ── Read models ──

/// <summary>Where an output's value comes from. Read with a fragment per source (ADR003, ADR009).</summary>
/// <param name="Sensitive">Whether it resolves to a reference to a secret rather than a value a reader may see.</param>
public abstract record OutputSourceModel(bool Sensitive);

/// <summary>Published by the tool itself. It is sensitive when the module says so.</summary>
public sealed record OwnOutputModel(bool Sensitive) : OutputSourceModel(Sensitive);

/// <summary>Answered by each environment version. It is sensitive when the blueprint promises a secret.</summary>
public sealed record DeclaredOutputModel(bool Sensitive) : OutputSourceModel(Sensitive);

public sealed record ReferenceOutputModel(bool Sensitive, ValueReferenceModel Reference) : OutputSourceModel(Sensitive);

/// <param name="Text">
/// The string with its placeholders. Each placeholder is a name from the output vocabulary in <c>{{ }}</c>.
/// </param>
public sealed record TemplateOutputModel(bool Sensitive, string Text) : OutputSourceModel(Sensitive);

/// <param name="Name">The secret's name, a literal or a template over the output vocabulary.</param>
/// <param name="Key">The key whose value it is. Null for the whole secret.</param>
public sealed record SecretOutputModel(bool Sensitive, string Name, string? Key) : OutputSourceModel(Sensitive);

/// <summary>A field of an object the chart installed, read from the cluster after the apply.</summary>
/// <param name="Name">The object's name, a literal or a template over the output vocabulary.</param>
/// <param name="Path">The field, as a plain JSONPath — <c>.status.loadBalancer.ingress[0].hostname</c>.</param>
public sealed record ExtractOutputModel(bool Sensitive, string ApiVersion, string Kind, string Name, string Path)
    : OutputSourceModel(Sensitive);

/// <summary>Maps an output's source to its read model.</summary>
public static class OutputSourceProjection
{
    public static OutputSourceModel Model(OutputSource source) => source switch
    {
        OwnOutput own => new OwnOutputModel(own.Sensitive),
        DeclaredOutput declared => new DeclaredOutputModel(declared.Sensitive),
        ReferenceOutput reference => new ReferenceOutputModel(
            reference.Sensitive, ValueExpressionProjection.Model(reference.Reference)),
        TemplateOutput template => new TemplateOutputModel(template.Sensitive, template.Text),
        SecretOutput secret => new SecretOutputModel(secret.Sensitive, secret.Name, secret.Key),
        ExtractOutput extract => new ExtractOutputModel(extract.Sensitive, extract.ApiVersion, extract.Kind, extract.Name, extract.Path),
        _ => throw new InvalidOperationException($"No read model for {Article.Before(source.Type)} output.")
    };
}

// ── Inputs ──

/// <summary>
/// Where an output comes from, as an input. Exactly one member is set, named for its source (ADR009).
/// </summary>
/// <param name="Template">
/// A string with placeholders. Each placeholder is a name from the output vocabulary in <c>{{ }}</c>.
/// </param>
public sealed record OutputSourceInput(
    OwnOutputInput? Own = null,
    DeclaredOutputInput? Declared = null,
    ValueReferenceInput? Reference = null,
    string? Template = null,
    SecretOutputInput? Secret = null,
    ExtractOutputInput? Extract = null);

/// <param name="Sensitive">Set as the module says: true for a Terraform output marked <c>sensitive</c>.</param>
public sealed record OwnOutputInput(bool Sensitive = false);

/// <param name="Sensitive">Whether each environment's answer is a secret, which readers do not see.</param>
public sealed record DeclaredOutputInput(bool Sensitive = false);

/// <param name="Name">The secret's name, a literal or a template over the output vocabulary.</param>
/// <param name="Key">The key whose value it is. Null for the whole secret.</param>
public sealed record SecretOutputInput(string Name, string? Key = null);

/// <param name="ApiVersion">The object's API version — <c>v1</c>, <c>networking.k8s.io/v1</c>.</param>
/// <param name="Kind">Its kind — <c>Service</c>, <c>Ingress</c>; never a <c>Secret</c>.</param>
/// <param name="Name">Its name, a literal or a template over the output vocabulary.</param>
/// <param name="Path">The field, as a plain JSONPath — <c>.status.loadBalancer.ingress[0].hostname</c>.</param>
public sealed record ExtractOutputInput(string ApiVersion, string Kind, string Name, string Path);

/// <summary>Maps an output's source from the wire into the domain. Its refusals name the output.</summary>
internal static class OutputSourceMapping
{
    /// <summary>
    /// The source sent for <paramref name="name"/>. Null when none is sent, which means the tool publishes the output
    /// itself.
    /// </summary>
    internal static OutputSource? ToSource(string name, OutputSourceInput? source)
    {
        if (source is null)
            return null;

        var subject = $"'{name.Trim()}'";
        var given = new object?[] { source.Own, source.Declared, source.Reference, source.Template, source.Secret, source.Extract }
            .Count(member => member is not null);

        if (given != 1)
        {
            throw new OrchestratorDomainException(
                $"{subject} comes from one place — own, declared, reference, template, secret or extract — and "
                + $"{(given == 0 ? "none was given" : $"{given} were given")}.");
        }

        // The reference names the output in its own refusals.
        var reference = source.Reference is { } read ? ValueExpressionMapping.ToReference(read, subject, forOutput: true) : null;

        return RefusalWording.For<OutputSource>(subject, () => source switch
        {
            { Own: { } own } => new OwnOutput(own.Sensitive),
            { Declared: { } declared } => new DeclaredOutput(declared.Sensitive),
            { Template: { } template } => new TemplateOutput(template),
            { Secret: { } secret } => new SecretOutput(secret.Name, secret.Key),
            { Extract: { } extract } => new ExtractOutput(extract.ApiVersion, extract.Kind, extract.Name, extract.Path),
            _ => new ReferenceOutput(reference!)
        });
    }
}
