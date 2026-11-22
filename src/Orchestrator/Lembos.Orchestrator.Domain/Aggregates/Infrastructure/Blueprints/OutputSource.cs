using System.Text.RegularExpressions;
using Lembos.Core;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

/// <summary>Where an output's value comes from. Each member has a record type of its own.</summary>
public enum OutputSourceType
{
    Own = 1,

    Extract = 2,

    Reference = 3,

    Template = 4,

    Secret = 5,

    Declared = 6
}

/// <summary>
/// Where one output of a level comes from: the tool's own outputs, each environment version's answer, or what the
/// platform reads after the apply, for a chart that publishes nothing. One record per <see cref="OutputSourceType"/>
/// (ADR003).
/// </summary>
/// <remarks>
/// The source decides whether an output is sensitive. A module says it of its own outputs, a blueprint promises it of
/// an output each environment declares, and a secret is sensitive by what it is.
/// </remarks>
public abstract record OutputSource : PolymorphicValueObject<OutputSourceType>
{
    private protected OutputSource() { }

    /// <summary>Whether it resolves to a reference to a secret rather than a value a reader may see.</summary>
    public abstract bool Sensitive { get; }

    /// <summary>Every reference it reads, for checking and for "what does this depend on".</summary>
    public virtual IReadOnlyList<ValueReference> Reads => [];

    /// <summary>
    /// Whether the platform reads it after the apply. Every output of a chart must be read so, and no output of a tool
    /// that has outputs of its own.
    /// </summary>
    public bool IsReadAfterApply => this is ReferenceOutput or TemplateOutput or SecretOutput or ExtractOutput;

    /// <summary>Round-trips through the parser, which is the one definition of what an output may read.</summary>
    private protected static ValueReference OutputReference(ValueReference reference) =>
        ValueVocabulary.TryResolveOutputReference(reference.ToString(), out var resolved, out var error)
            ? resolved == reference
                ? reference
                : throw new OrchestratorDomainException($"An output cannot read {reference}.")
            : throw new OrchestratorDomainException(RefusalWording.Sentence(error.TrimEnd('.')));

    /// <param name="what">What the text is, when it is not the output's template: <c>the secret's name</c>.</param>
    private protected static string OutputTemplate(string? text, string? what = null) =>
        ValueVocabulary.TryReadTemplateHoles(text, forOutput: true, out _, out var problem)
            ? text!.Trim()
            : throw new OrchestratorDomainException(RefusalWording.Sentence(what is null ? problem : $"{what} {problem}"));
}

/// <summary>Published by the tool itself, as a Terraform module publishes its outputs.</summary>
public sealed record OwnOutput : OutputSource
{
    /// <param name="sensitive">As the module says: a Terraform output marked <c>sensitive</c>.</param>
    public OwnOutput(bool sensitive) => Sensitive = sensitive;

    public override bool Sensitive { get; }

    public override OutputSourceType Type => OutputSourceType.Own;
}

/// <summary>
/// Answered by each environment version built from the blueprint, not produced by an apply: the ingress class, a size
/// tier. Only an environment blueprint promises one.
/// </summary>
public sealed record DeclaredOutput : OutputSource
{
    /// <param name="sensitive">Whether the blueprint promises a secret, whose answers are then hidden.</param>
    public DeclaredOutput(bool sensitive) => Sensitive = sensitive;

    public override bool Sensitive { get; }

    public override OutputSourceType Type => OutputSourceType.Declared;
}

/// <summary>One name in the output vocabulary: a value the chart was given, or what it was installed as.</summary>
public sealed record ReferenceOutput : OutputSource
{
    public ReferenceOutput(ValueReference reference) =>
        Reference = OutputReference(reference ?? throw new OrchestratorDomainException("A read output names what it reads."));

    public ValueReference Reference { get; }

    public override bool Sensitive => false;

    public override OutputSourceType Type => OutputSourceType.Reference;

    public override IReadOnlyList<ValueReference> Reads => [Reference];
}

/// <summary>Several names of the output vocabulary interpolated into a string: a host, a service's address.</summary>
public sealed record TemplateOutput : OutputSource
{
    public TemplateOutput(string text) => Text = OutputTemplate(text);

    public string Text { get; }

    public override bool Sensitive => false;

    public override OutputSourceType Type => OutputSourceType.Template;

    public override IReadOnlyList<ValueReference> Reads =>
        ValueVocabulary.TryReadTemplateHoles(Text, forOutput: true, out var holes, out _) ? holes : [];
}

/// <summary>
/// The secret that a sensitive value lives in, in the namespace the chart was installed into: the whole secret, or one
/// key's value. A consumer gets a reference it can mount, never the value.
/// </summary>
public sealed record SecretOutput : OutputSource
{
    /// <param name="name">The secret's name: a literal, or a template over the output vocabulary.</param>
    /// <param name="key">The key whose value it is. Null for the whole secret.</param>
    public SecretOutput(string name, string? key = null)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new OrchestratorDomainException("A secret output names the secret it reads.");

        Name = OutputTemplate(name, "the secret's name");
        Key = string.IsNullOrWhiteSpace(key) ? null : key.Trim();
    }

    public string Name { get; }

    public string? Key { get; }

    public override bool Sensitive => true;

    public override OutputSourceType Type => OutputSourceType.Secret;

    public override IReadOnlyList<ValueReference> Reads =>
        ValueVocabulary.TryReadTemplateHoles(Name, forOutput: true, out var holes, out _) ? holes : [];

    /// <summary>As an author reads it: <c>name#key</c>, or the name alone for the whole secret.</summary>
    public override string ToString() => Key is null ? Name : $"{Name}#{Key}";
}

/// <summary>
/// A field of an object the chart installed, read from the cluster after the apply: an ingress's address, not a
/// template of it. Never of a Secret, whose reference a <see cref="SecretOutput"/> hands out instead (see ADR014).
/// </summary>
public sealed partial record ExtractOutput : OutputSource
{
    /// <param name="name">The object's name: a literal, or a template over the output vocabulary.</param>
    /// <param name="path">The field, as a plain JSONPath: <c>.status.loadBalancer.ingress[0].hostname</c>.</param>
    public ExtractOutput(string apiVersion, string kind, string name, string path)
    {
        ApiVersion = ApiVersionPattern().IsMatch(apiVersion?.Trim() ?? string.Empty)
            ? apiVersion!.Trim()
            : throw new OrchestratorDomainException(
                $"'{apiVersion}' is not an API version. Write it as the object does — v1, apps/v1, networking.k8s.io/v1.");
        Kind = KindPattern().IsMatch(kind?.Trim() ?? string.Empty)
            ? kind!.Trim()
            : throw new OrchestratorDomainException($"'{kind}' is not a kind. Write it as the object does — Service, Ingress.");

        if (Kind == "Secret")
        {
            throw new OrchestratorDomainException(
                "A Secret's values are never read into an output. Read it as a secret output, which hands out where it is.");
        }

        if (string.IsNullOrWhiteSpace(name))
            throw new OrchestratorDomainException($"An output read from {Article.Before(Kind)} names the object it reads.");

        Name = OutputTemplate(name, "the object's name");
        Path = ObjectPath.Parse(path).ToString();
    }

    public string ApiVersion { get; }

    public string Kind { get; }

    public string Name { get; }

    /// <summary>The field's path, as the parser writes it back.</summary>
    public string Path { get; }

    /// <summary>The path's segments, which the Worker walks.</summary>
    public ObjectPath Field => ObjectPath.Parse(Path);

    public override bool Sensitive => false;

    public override OutputSourceType Type => OutputSourceType.Extract;

    public override IReadOnlyList<ValueReference> Reads =>
        ValueVocabulary.TryReadTemplateHoles(Name, forOutput: true, out var holes, out _) ? holes : [];

    /// <summary>As an author reads it: <c>networking.k8s.io/v1 Ingress {{ release.name }} .status…</c>.</summary>
    public override string ToString() => $"{ApiVersion} {Kind} {Name} {Path}";

    [GeneratedRegex("^([a-z0-9]([a-z0-9.-]*[a-z0-9])?/)?v[0-9]+([a-z]+[0-9]*)?$")]
    private static partial Regex ApiVersionPattern();

    [GeneratedRegex("^[A-Z][A-Za-z0-9]*$")]
    private static partial Regex KindPattern();
}
