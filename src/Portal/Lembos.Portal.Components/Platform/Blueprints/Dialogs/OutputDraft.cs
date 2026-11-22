using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared.Contract;
using Lembos.Portal.Components.Shared.Schema;
using Lembos.Portal.Components.Shared.Values;

namespace Lembos.Portal.Components.Platform.Blueprints.Dialogs;

/// <summary>One output as the flat editor holds it while its row is open.</summary>
public sealed class OutputDraft
{
    public const string Own = "Own";
    public const string Reference = "Reference";
    public const string Template = "Template";
    public const string Secret = "Secret";
    public const string Declared = "Declared";
    public const string Extract = "Extract";

    /// <summary>
    /// The name that the output had when it was opened, or null for an output that is being added. A save names the
    /// output by it, because the draft may rename the output.
    /// </summary>
    public string? OpenedAs { get; init; }

    public string Name { get; set; } = string.Empty;

    public string? Description { get; set; }

    public SchemaTypeDraft Type { get; set; } = new();

    /// <summary>
    /// Whether an own or declared output says that it is sensitive. A secret is always sensitive, and the other sources
    /// never are.
    /// </summary>
    public bool Sensitive { get; set; }

    /// <summary>
    /// Where the output's value comes from, in the words of <see cref="ContractPresentation.OutputSources"/>.
    /// </summary>
    public string Source { get; set; } = Own;

    public string? ReadFrom { get; set; }

    public string? SecretName { get; set; }

    /// <summary>The key whose value the output is. It is empty for the whole secret.</summary>
    public string? SecretKey { get; set; }

    /// <summary>The API version of the object an extract output reads — <c>networking.k8s.io/v1</c>.</summary>
    public string? ObjectApiVersion { get; set; }

    /// <summary>Its kind — <c>Ingress</c>.</summary>
    public string? ObjectKind { get; set; }

    /// <summary>Its name, a template over the output vocabulary — <c>{{ release.name }}</c>.</summary>
    public string? ObjectName { get; set; }

    /// <summary>The field read, as a JSONPath — <c>.status.loadBalancer.ingress[0].hostname</c>.</summary>
    public string? FieldPath { get; set; }

    public static OutputDraft From(IOutputDefinitionFields output) => new()
    {
        OpenedAs = output.Name,
        Name = output.Name,
        Description = output.Description,
        Type = SchemaTypeDraft.From(output.TypeSchema),
        Sensitive = output.Source.Sensitive,
        Source = ContractPresentation.OutputSourceWord(output.Source),
        ReadFrom = output.Source switch
        {
            IReferenceOutputFields reference => reference.Reference.Written,
            ITemplateOutputFields template => template.Text,
            _ => null
        },
        SecretName = (output.Source as ISecretOutputFields)?.Name,
        SecretKey = (output.Source as ISecretOutputFields)?.Key,
        ObjectApiVersion = (output.Source as IExtractOutputFields)?.ApiVersion,
        ObjectKind = (output.Source as IExtractOutputFields)?.Kind,
        ObjectName = (output.Source as IExtractOutputFields)?.Name,
        FieldPath = (output.Source as IExtractOutputFields)?.Path
    };

    /// <summary>A secret is always sensitive. An own or declared output is sensitive when it says so.</summary>
    public bool IsSensitive => Source == Secret || (Source is Own or Declared && Sensitive);

    /// <summary>The source as a save sends it: one member, named for the source.</summary>
    public OutputSourceInput ToInput() => Source switch
    {
        Reference => new OutputSourceInput { Reference = ValueExpressions.Read(ReadFrom?.Trim() ?? string.Empty) },
        Template => new OutputSourceInput { Template = ReadFrom?.Trim() },
        Secret => new OutputSourceInput
        {
            Secret = new SecretOutputInput
            {
                Name = SecretName?.Trim() ?? string.Empty,
                Key = string.IsNullOrWhiteSpace(SecretKey) ? null : SecretKey.Trim()
            }
        },
        Declared => new OutputSourceInput { Declared = new DeclaredOutputInput { Sensitive = Sensitive } },
        Extract => new OutputSourceInput
        {
            Extract = new ExtractOutputInput
            {
                ApiVersion = ObjectApiVersion?.Trim() ?? string.Empty,
                Kind = ObjectKind?.Trim() ?? string.Empty,
                Name = ObjectName?.Trim() ?? string.Empty,
                Path = FieldPath?.Trim() ?? string.Empty
            }
        },
        _ => new OutputSourceInput { Own = new OwnOutputInput { Sensitive = Sensitive } }
    };

    public string? Problem() =>
        string.IsNullOrWhiteSpace(Name) ? "An output needs a name."
        : Type.Problem() is { } type ? type
        : Source is Reference or Template && string.IsNullOrWhiteSpace(ReadFrom) ? $"'{Name.Trim()}': say where it is read from."
        : Source == Secret && string.IsNullOrWhiteSpace(SecretName) ? $"'{Name.Trim()}': name the secret it reads."
        : Source == Extract && (string.IsNullOrWhiteSpace(ObjectApiVersion) || string.IsNullOrWhiteSpace(ObjectKind)
                                || string.IsNullOrWhiteSpace(ObjectName) || string.IsNullOrWhiteSpace(FieldPath))
            ? $"'{Name.Trim()}': name the object it reads — its API version, kind and name — and the field."
        : null;

    /// <summary>The type's members as rows below the output, with an add row under every object.</summary>
    public IReadOnlyList<TypeRow> Tree()
    {
        var draft = new InputDraft { Type = Type };
        return draft.Tree();
    }
}
