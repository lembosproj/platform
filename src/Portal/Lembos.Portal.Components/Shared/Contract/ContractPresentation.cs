using Lembos.Orchestrator.GraphQL.Client;

namespace Lembos.Portal.Components.Shared.Contract;

/// <summary>
/// How a version's inputs and outputs are worded in a table, so that the view and the sheets use the same words.
/// </summary>
public static class ContractPresentation
{
    public const string Spec = "Spec";
    public const string Environment = "Environment";

    /// <summary>
    /// Not an <c>InputProvider</c>. It is the word for a place that the blueprint answers and nobody may change.
    /// </summary>
    public const string Blueprint = "Blueprint";

    /// <summary>
    /// Whether an input of a blueprint of this type may be left to the environment. Only the inputs of an environment
    /// blueprint may be, because its environment versions answer them. The server refuses the rest.
    /// </summary>
    public static bool MayLeaveToEnvironment(string blueprintType) =>
        string.Equals(blueprintType, Environment, StringComparison.Ordinal);

    /// <summary>
    /// Who answers an input, or a member, that nobody has bound yet: the environment on an environment blueprint, whose
    /// inputs are its environment's, and the spec on any other. The server's import starts them the same way (ADR018).
    /// </summary>
    public static string NewcomerFor(string blueprintType) => MayLeaveToEnvironment(blueprintType) ? Environment : Spec;

    /// <summary>
    /// The one word for who provides a bound place: <c>Spec</c>, <c>Environment</c>, or <c>Blueprint</c> where the
    /// place is closed. A closed place is one that the blueprint answers and nobody may change.
    /// </summary>
    public static string ProviderLabel(string? provider) => string.IsNullOrEmpty(provider) ? Blueprint : provider;

    /// <summary>
    /// Who has to act for an input, worked out from all of its places. <c>User</c> where every place is the spec's,
    /// which means the component team's. <c>Platform</c> where no place is the spec's, so each one is the blueprint's
    /// own answer or the environment's. <c>Combined</c> where there are both.
    /// </summary>
    /// <remarks>
    /// This word helps a reader scan a table for what one side has to supply. It does not say where to supply it.
    /// <c>Platform</c> covers both a fixed answer and an obligation on every environment version, so each place keeps
    /// its own <see cref="ProviderLabel"/>. The word also says nothing about what the value means: in ADR014 a
    /// provider is permission to answer.
    /// </remarks>
    /// <param name="providers">Each bound place's word, as <see cref="ProviderLabel"/> gives it.</param>
    public static string Owner(IEnumerable<string> providers)
    {
        var distinct = providers.Distinct(StringComparer.Ordinal).ToList();

        if (distinct.Count == 0)
            return "—";

        var users = distinct.Count(IsUsers);

        return users == distinct.Count ? "User" : users == 0 ? "Platform" : "Combined";
    }

    /// <summary>The one word that every place below has, or null where the places differ.</summary>
    public static string? Uniform(IEnumerable<string> providers) =>
        providers.Distinct(StringComparer.Ordinal).ToList() is [var single] ? single : null;

    private static bool IsUsers(string provider) => provider is Spec;

    /// <summary>
    /// Each source that an output's value can come from, with its word and who publishes it. The words are the ones the
    /// editor's select offers. The <c>Module</c> publishes its own outputs. The <c>Platform</c> reads a reference, a
    /// template, a secret or a field of an object that the chart installed, after the run. Each <c>Environment</c>
    /// publishes the outputs it declares on its version.
    /// </summary>
    public static IReadOnlyList<(string Source, string Label, string Publisher)> OutputSources(bool isEnvironment) =>
    [
        ("Own", "Module", "Module"),
        ("Reference", "Reference", "Platform"),
        ("Template", "Template", "Platform"),
        ("Secret", "Secret", "Platform"),
        ("Extract", "Object field", "Platform"),
        .. isEnvironment ? [("Declared", "Environment", "Environment")] : Array.Empty<(string, string, string)>()
    ];

    /// <summary>
    /// The sources an output of a level may have, by the same rule that the server checks. The platform reads a chart's
    /// outputs after the apply, because Helm publishes nothing itself. Any other tool publishes its own outputs. The
    /// output's current source stays in the list. So a source that the tool no longer takes, because the draft's tool
    /// changed, is still shown as what it is.
    /// </summary>
    /// <param name="current">The source the output has now, or null for a new one.</param>
    public static IReadOnlyList<(string Source, string Label, string Publisher)> OutputSourcesFor(
        bool isEnvironment, bool isHelm, string? current = null) =>
        [.. OutputSources(isEnvironment).Where(entry => OutputSourceFits(entry.Source, isHelm) || entry.Source == current)];

    /// <summary>
    /// Whether a level built with the tool takes an output source. A source that each environment declares fits any
    /// level.
    /// </summary>
    public static bool OutputSourceFits(string source, bool isHelm) => source == "Declared" || (source == "Own") != isHelm;

    /// <summary>
    /// Who publishes an output, in the words of the Publisher column. How the platform reads the output is in the Read
    /// from column (<see cref="OutputSource"/>).
    /// </summary>
    public static string OutputPublisher(IOutputDefinitionFields output)
    {
        var word = OutputSourceWord(output.Source);
        return OutputSources(isEnvironment: true).FirstOrDefault(source => source.Source == word).Publisher ?? word;
    }

    /// <summary>
    /// The word from <see cref="OutputSources"/> for an output's source, worked out from the source's fragment.
    /// </summary>
    public static string OutputSourceWord(IOutputSourceFields source) => source switch
    {
        IOwnOutputFields => "Own",
        IDeclaredOutputFields => "Declared",
        IReferenceOutputFields => "Reference",
        ITemplateOutputFields => "Template",
        IExtractOutputFields => "Extract",
        _ => "Secret"
    };

    /// <summary>
    /// What the platform reads an output from, as written. A secret is shown by its name, and by its key where the
    /// output is one key's value. Null where the tool or an environment answers the output.
    /// </summary>
    public static string? OutputSource(IOutputDefinitionFields output) => output.Source switch
    {
        IReferenceOutputFields reference => reference.Reference.Written,
        ITemplateOutputFields template => template.Text,
        ISecretOutputFields { Key: { } key } secret => $"secret {secret.Name} / {key}",
        ISecretOutputFields secret => $"secret {secret.Name}",
        IExtractOutputFields extract => $"{extract.Kind} {extract.Name} {extract.Path}",
        _ => null
    };

    /// <summary>
    /// A secret reference as one line, the way the server writes it: <c>secret:path#key</c>, with <c>@version</c>
    /// where a version is pinned. It is a pointer, not the secret itself, so it is shown as written (ADR014).
    /// </summary>
    public static string DescribeSecret(string vaultPath, string key, string? version) =>
        $"secret:{vaultPath}#{key}{(string.IsNullOrWhiteSpace(version) ? "" : $"@{version}")}";

    /// <summary>The name of the side for use in a sentence, such as "The spec".</summary>
    public static string Side(string provider) => provider switch
    {
        Spec => "The spec",
        Environment => "The environment",
        _ => provider
    };

    /// <summary>
    /// How many characters of a description a row shows before it is cut. The rest is shown on hover.
    /// </summary>
    public const int DescriptionLength = 80;

    /// <summary>
    /// A description short enough to sit under its name. It is cut after the last word that fits, so a row shows the
    /// start of a sentence rather than half a word. Null where the whole description fits.
    /// </summary>
    /// <remarks>
    /// A reader scans a row for its name. A module's long paragraph about one input would push the next input out of
    /// view. So the whole description is shown on hover, the way a long value is.
    /// </remarks>
    public static string? CutDescription(string description, int max = DescriptionLength)
    {
        var flat = description.ReplaceLineEndings(" ").Trim();
        if (flat.Length <= max)
            return null;

        var space = flat.LastIndexOf(' ', max - 1);
        var cut = space > max / 2 ? flat[..space] : flat[..(max - 1)];
        return $"{cut.TrimEnd(' ', ',', ';', ':', '.')}…";
    }
}
