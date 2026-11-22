using System.Text.Json.Nodes;
using Lembos.Orchestrator.GraphQL.Client.Internal;

namespace Lembos.Platform.Worker.Workflows.Inspection;

/// <summary>
/// A Terraform or OpenTofu module's interface: its <c>variable</c> and <c>output</c> blocks, and the providers it
/// needs, read from the files the tool that applies it reads (<see cref="FilesOf"/>, ADR018).
/// </summary>
/// <remarks>Only the module directory's own files are read; a nested module is that module's business.</remarks>
internal static class TerraformInterface
{
    /// <summary>
    /// The module's files the tool reads, by name: Terraform's <c>*.tf</c>; OpenTofu's <c>*.tf</c> and <c>*.tofu</c>,
    /// where <c>x.tofu</c> takes the place of <c>x.tf</c> beside it, so a module can carry what only OpenTofu reads.
    /// </summary>
    /// <remarks>Read as the tool reads them, or the inspection would show inputs that the tool never sees.</remarks>
    internal static IReadOnlyList<string> FilesOf(string moduleDirectory, BlueprintToolType tool)
    {
        var tf = System.IO.Directory.EnumerateFiles(moduleDirectory, "*.tf", SearchOption.TopDirectoryOnly);

        if (tool != BlueprintToolType.OpenTofu)
            return [.. tf.Order(StringComparer.Ordinal)];

        var tofu = System.IO.Directory.EnumerateFiles(moduleDirectory, "*.tofu", SearchOption.TopDirectoryOnly).ToList();
        var replaced = tofu.Select(file => Path.ChangeExtension(file, ".tf")).ToHashSet(StringComparer.Ordinal);

        return [.. tf.Where(file => !replaced.Contains(file)).Concat(tofu).Order(StringComparer.Ordinal)];
    }

    public static SourceInterfaceReading Read(string moduleDirectory, BlueprintToolType tool)
    {
        var files = FilesOf(moduleDirectory, tool);

        if (files.Count == 0)
            throw new SourceInterfaceException("The module directory holds no .tf files.");

        var inputs = new List<DiscoveredInput>();
        var outputs = new List<DiscoveredOutput>();
        var declared = new Dictionary<string, (string Source, IReadOnlyList<string> Aliases)>(StringComparer.Ordinal);
        var used = new HashSet<(string LocalName, string? Alias)>();
        var configured = new HashSet<(string LocalName, string? Alias)>();

        foreach (var file in files)
        {
            IReadOnlyList<Hcl.Block> blocks;

            try
            {
                blocks = Hcl.Parse(File.ReadAllText(file));
            }
            catch (Exception error) when (error is not SourceInterfaceException)
            {
                throw new SourceInterfaceException($"{Path.GetFileName(file)} could not be read: {error.Message}", error);
            }

            foreach (var block in blocks)
            {
                switch (block)
                {
                    case { Type: "variable", Labels: [var name] } when inputs.All(input => input.Name != name):
                        inputs.Add(Variable(name, block.Body));
                        break;

                    case { Type: "output", Labels: [var name] } when outputs.All(output => output.Name != name):
                        outputs.Add(new DiscoveredOutput(
                            name,
                            TypeSchema: null,
                            Text(block.Body, "description"),
                            Flag(block.Body, "sensitive")));
                        break;

                    case { Type: "terraform" }:
                        foreach (var required in block.Body.Blocks.Where(nested => nested.Type == "required_providers"))
                        {
                            foreach (var (localName, entry) in required.Body.Attributes)
                                declared.TryAdd(localName, Requirement(localName, entry));
                        }

                        break;

                    case { Type: "resource" or "data", Labels: [var resourceType, ..] }:
                        used.Add(UsedBy(resourceType, block.Body));
                        break;

                    case { Type: "provider", Labels: [var localName] }:
                        configured.Add((localName, Text(block.Body, "alias")));
                        break;
                }
            }
        }

        return new SourceInterfaceReading(inputs, outputs, PublishesOutputs: true, Providers(declared, used, configured));
    }

    /// <summary>
    /// The provider configurations a module needs from its caller, which is the step's root module (ADR011). These are
    /// each provider it declares, by every alias it asks to be passed, and the hashicorp provider that a resource
    /// type's prefix names where the module does not declare that provider.
    /// </summary>
    /// <remarks>
    /// A declared provider's default configuration is needed unless the module takes it only by alias and no resource
    /// uses it without one. A provider the module configures in a <c>provider</c> block of its own is marked, because a
    /// caller cannot hand it one.
    /// </remarks>
    private static IReadOnlyList<DiscoveredProvider> Providers(
        IReadOnlyDictionary<string, (string Source, IReadOnlyList<string> Aliases)> declared,
        IReadOnlySet<(string LocalName, string? Alias)> used,
        IReadOnlySet<(string LocalName, string? Alias)> configured)
    {
        var providers = new List<DiscoveredProvider>();

        foreach (var (localName, (source, aliases)) in declared)
        {
            if (aliases.Count == 0 || used.Contains((localName, null)))
                providers.Add(new DiscoveredProvider(localName, source, null));

            providers.AddRange(aliases.Select(alias => new DiscoveredProvider(localName, source, alias)));
        }

        providers.AddRange(used
            .Select(use => use.LocalName)
            .Where(localName => localName != "terraform" && !declared.ContainsKey(localName))
            .Distinct(StringComparer.Ordinal)
            .Select(localName => new DiscoveredProvider(localName, $"hashicorp/{localName}", null)));

        return
        [
            .. providers
                .Select(provider => provider with { ConfiguredByModule = configured.Contains((provider.LocalName, provider.Alias)) })
                .OrderBy(provider => provider.LocalName, StringComparer.Ordinal)
                .ThenBy(provider => provider.Alias ?? string.Empty, StringComparer.Ordinal)
        ];
    }

    /// <summary>
    /// A <c>required_providers</c> entry: its source, and the aliases its <c>configuration_aliases</c> ask a caller to
    /// pass. An entry with no source, or one that is only a version string (the old shorthand), takes the name's
    /// hashicorp source.
    /// </summary>
    private static (string Source, IReadOnlyList<string> Aliases) Requirement(string localName, Hcl.Expression entry)
    {
        if (entry is not Hcl.Object { Members: var members })
            return ($"hashicorp/{localName}", []);

        var source = members
            .Where(member => member.Key == "source")
            .Select(member => member.Value is Hcl.Literal { Value: JsonValue value } && value.TryGetValue<string>(out var text)
                ? text.Trim()
                : null)
            .FirstOrDefault(text => text is { Length: > 0 });

        var aliases = members
            .Where(member => member.Key == "configuration_aliases")
            .SelectMany(member => member.Value is Hcl.Tuple { Items: var items } ? items : [])
            .OfType<Hcl.Name>()
            .Select(name => name.Text)
            .Where(text => text.StartsWith(localName + ".", StringComparison.Ordinal))
            .Select(text => text[(localName.Length + 1)..])
            .Distinct(StringComparer.Ordinal)
            .ToList();

        return (source ?? $"hashicorp/{localName}", aliases);
    }

    /// <summary>
    /// The provider configuration a resource or data source uses: the one its <c>provider</c> argument names, or the
    /// default one of the provider its type's prefix names — <c>aws_instance</c>'s is <c>aws</c>.
    /// </summary>
    private static (string LocalName, string? Alias) UsedBy(string resourceType, Hcl.Body body)
    {
        if (body.Attributes.TryGetValue("provider", out var named) && named is Hcl.Name { Text: var text })
        {
            var dot = text.IndexOf('.', StringComparison.Ordinal);
            return dot < 0 ? (text, null) : (text[..dot], text[(dot + 1)..]);
        }

        var underscore = resourceType.IndexOf('_', StringComparison.Ordinal);
        return (underscore < 0 ? resourceType : resourceType[..underscore], null);
    }

    private static DiscoveredInput Variable(string name, Hcl.Body body)
    {
        var type = body.Attributes.TryGetValue("type", out var constraint) ? TerraformTypes.ToSchema(constraint) : null;

        // The condition is an expression this does not evaluate; its message says what it requires.
        var validations = body.Blocks
            .Where(block => block.Type == "validation")
            .Select(block => Text(block.Body, "error_message"))
            .OfType<string>()
            .ToList();

        if (validations.Count > 0)
        {
            type ??= [];
            type[TerraformTypes.Validations] = new JsonArray([.. validations.Select(message => JsonValue.Create(message))]);
        }

        // A default that is not a constant cannot be one in HCL; read as none rather than guessed at.
        var hasDefault = body.Attributes.TryGetValue("default", out var defaultExpression);
        var defaultJson = hasDefault && Hcl.TryConstant(defaultExpression!, out var value)
            ? value?.ToJsonString() ?? "null"
            : null;

        return new DiscoveredInput(
            name,
            type?.ToJsonString(),
            Required: !hasDefault,
            Text(body, "description"),
            defaultJson is "null" ? null : defaultJson);
    }

    private static string? Text(Hcl.Body body, string attribute) =>
        body.Attributes.TryGetValue(attribute, out var expression)
        && expression is Hcl.Literal { Value: JsonValue value }
        && value.TryGetValue<string>(out var text)
        && text.Trim().Length > 0
            ? text.Trim()
            : null;

    private static bool Flag(Hcl.Body body, string attribute) =>
        body.Attributes.TryGetValue(attribute, out var expression)
        && expression is Hcl.Literal { Value: JsonValue value }
        && value.TryGetValue<bool>(out var flag)
        && flag;
}
