using System.Text.Json;
using System.Text.Json.Nodes;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery;

/// <summary>
/// What a set of declared values came to, and what could not be read yet.
/// </summary>
/// <param name="Unresolved">
/// References that named something the context does not carry, in the form an author wrote them.
/// </param>
public sealed record InputResolution(string? Json, IReadOnlyList<string> Unresolved)
{
    public bool IsComplete => Unresolved.Count == 0;

    public static InputResolution Nothing { get; } = new(null, []);
}

/// <summary>
/// Turns a version's declared values into the resolved inputs an instance should be running with.
/// </summary>
/// <remarks>
/// The same spec version resolves differently in every destination, so only this step can say what
/// <c>ingress.host</c> became in <c>payments/prod</c>. It substitutes and does not evaluate: there is no arithmetic,
/// no conditionals and no loops (<c>ValueVocabulary</c> says why). An absent value is reported, not fatal, so a reader
/// can tell "not yet" from "never".
/// </remarks>
public static class InputResolver
{
    public static InputResolution Resolve(
        IReadOnlyList<InputValue> values,
        ResolutionContext context)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(context);

        if (values.Count == 0)
            return InputResolution.Nothing;

        var root = new JsonObject();
        var unresolved = new List<string>();

        // A value whole before any part of it — `ports` before `ports[0].port` — so a part lies over the whole rather
        // than being written away by it, whatever order the values were stored in.
        foreach (var value in values.OrderBy(value => ValuePath.Parse(value.Name).Count))
        {
            var resolved = ResolveOne(value, context, unresolved);

            // A value that could not be read is left out rather than written as null. A blueprint
            // distinguishes an absent parameter from one explicitly set to nothing, and inventing the
            // second would be a decision the platform has no standing to make.
            if (resolved is null)
                continue;

            Place(root, value.Name, resolved);
        }

        return new InputResolution(ResolvedInputs.Canonical(root.ToJsonString()), unresolved);
    }

    /// <summary>
    /// What a blueprint level's declared inputs come to for one group, laid over what its spec resolved to.
    /// </summary>
    /// <remarks>
    /// Every input the blueprint answers is resolved against <paramref name="context"/>. A closed answer wins over what
    /// the spec supplied. An answer the blueprint opened to a side is a default, and what that side supplied wins over
    /// it. Objects merge member by member (ADR014). A slot dimension is passed under its own name where an input has
    /// that name and no closed answer gave it. Everything else is left to the spec or the module's default.
    /// A dimension is never sent under a name no input declares, because a tool refuses an argument that its module
    /// does not declare.
    /// </remarks>
    /// <param name="specValuesJson">
    /// What the spec version came to at this placement, or, for an environment's levels, what the environment version
    /// supplies. Null where there is none.
    /// </param>
    public static InputResolution ResolveDeclared(
        IReadOnlyCollection<InputDefinition> inputs,
        ResolutionContext context,
        string? specValuesJson = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(inputs);

        var names = inputs.Select(input => input.Name).ToHashSet(StringComparer.Ordinal);
        var values = ObjectOf(specValuesJson);

        if (names.Count == 0)
            return new InputResolution(ResolvedInputs.Canonical(values.ToJsonString()), []);

        var unresolved = new List<string>();
        var declared = new JsonObject();

        foreach (var input in inputs)
        {
            // A default the blueprint opened to a side is that side's to move, so what was supplied lies over it
            // — member by member, so moving `ingress.enabled` keeps the templated `ingress.host` (ADR014).
            if (input.DefaultValue is { } defaults
                && ResolveDeclaredValue(defaults, context, unresolved) is { } resolvedDefaults)
            {
                if (values[input.Name] is { } supplied)
                {
                    values.Remove(input.Name);
                    values[input.Name] = Layer(resolvedDefaults, supplied);
                }
                else
                {
                    values[input.Name] = resolvedDefaults;
                }
            }

            if (input.ClosedValue is { } closed && ResolveDeclaredValue(closed, context, unresolved) is { } resolved)
                declared[input.Name] = resolved;
        }

        foreach (var (key, dimension) in context.SlotDimensions)
        {
            if (names.Contains(key) && !declared.ContainsKey(key))
                declared[key] = JsonValue.Create(dimension);
        }

        MergeOver(values, declared);

        return new InputResolution(ResolvedInputs.Canonical(values.ToJsonString()), unresolved);
    }

    /// <summary>
    /// What a chart ran with: the values a tool step was sent, laid over the defaults its level declares. Maps merge
    /// and anything else is replaced, as Helm does with the values it is given.
    /// </summary>
    /// <remarks>
    /// An output mapping's <c>values.*</c> reads this (ADR014). A tool step is sent only what something answered, so
    /// without the defaults an output mapped from a chart default would resolve to nothing.
    /// </remarks>
    /// <param name="defaults">Each input's name and declared default, as JSON. An input that declares none is
    /// skipped.</param>
    public static string LaidOverDefaults(string? valuesJson, IEnumerable<(string Name, string? DeclaredDefault)> defaults)
    {
        var values = new JsonObject();

        foreach (var (name, declared) in defaults)
        {
            if (declared is not null && TryParse(declared) is { } node)
                values[name] = node;
        }

        MergeOver(values, ObjectOf(valuesJson));
        return values.ToJsonString();
    }

    /// <summary>
    /// What a step of a tool with no outputs of its own produced, read from the mappings its outputs declare
    /// (ADR012).
    /// </summary>
    /// <remarks>
    /// The output vocabulary is the parameters vocabulary plus the step's values and the release it installed. An
    /// output
    /// that cannot be read is left out and reported, so a consumer is told what is missing instead of getting an empty
    /// string. A secret mapping becomes a reference to the secret, never its value.
    /// </remarks>
    public static InputResolution ResolveOutputs(IEnumerable<OutputDefinition> declared, ResolutionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var read = declared.Where(output => output.Source.IsReadAfterApply).ToList();

        if (read.Count == 0)
            return InputResolution.Nothing;

        var outputs = new JsonObject();
        var unresolved = new List<string>();

        foreach (var output in read)
        {
            var value = output.Source switch
            {
                ReferenceOutput reference => ReadReference(reference.Reference, context, unresolved),
                TemplateOutput template => Interpolate(template.Text, context, unresolved, forOutput: true),
                SecretOutput secret => SecretReference(secret, context, unresolved),
                _ => null
            };

            if (value is not null)
                outputs[output.Name] = value;
        }

        return new InputResolution(ResolvedInputs.Canonical(outputs.ToJsonString()), unresolved);
    }

    /// <summary>
    /// The objects a chart's extract outputs read, each name worked out from the output vocabulary. The Worker reads
    /// them
    /// from the cluster once the chart is installed and its tests have passed (ADR014). A name that cannot be worked
    /// out
    /// leaves its output out, and is reported.
    /// </summary>
    public static (IReadOnlyList<OutputExtraction> Extractions, IReadOnlyList<string> Unresolved) ResolveExtractions(
        IEnumerable<OutputDefinition> declared,
        ResolutionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var extractions = new List<OutputExtraction>();
        var unresolved = new List<string>();

        foreach (var output in declared)
        {
            if (output.Source is ExtractOutput extract
                && Interpolate(extract.Name, context, unresolved, forOutput: true) is { } name)
            {
                extractions.Add(new OutputExtraction(output.Name, extract.ApiVersion, extract.Kind, AsText(name), extract.Field));
            }
        }

        return (extractions, unresolved);
    }

    /// <summary>
    /// The secret a sensitive output lives in, as a consumer mounts it: its namespace and name, and the key where the
    /// output is one key's value, not the whole secret.
    /// </summary>
    private static JsonNode? SecretReference(SecretOutput secret, ResolutionContext context, List<string> unresolved)
    {
        if (Interpolate(secret.Name, context, unresolved, forOutput: true) is not { } name)
            return null;

        if (context.Release is not { } release)
        {
            unresolved.Add("release.namespace");
            return null;
        }

        var reference = new JsonObject { ["namespace"] = release.Namespace, ["name"] = AsText(name) };

        if (secret.Key is { } key)
            reference["key"] = key;

        return new JsonObject { ["secretRef"] = reference };
    }

    /// <summary>
    /// Where a secret lives, as the module mounts it: its vault path with every hole filled, its key, and its version
    /// where one is pinned. Never the value, because a value passed as a variable would land in the tool's own state
    /// (ADR014). A path with an unfilled hole is left out whole, as a template is.
    /// </summary>
    private static JsonNode? VaultReference(SecretReference secret, ResolutionContext context, List<string> unresolved)
    {
        if (Interpolate(secret.VaultPath, context, unresolved) is not { } path)
            return null;

        var reference = new JsonObject { ["vault"] = AsText(path), ["key"] = secret.Key };

        if (secret.VaultVersion is { } version)
            reference["version"] = version;

        return new JsonObject { ["secretRef"] = reference };
    }

    /// <summary>
    /// One declared value. A composite is an object of the members that could be answered, or nothing where none could,
    /// so the module's own defaults apply instead of an empty object.
    /// </summary>
    private static JsonNode? ResolveDeclaredValue(
        DeclaredValue value,
        ResolutionContext context,
        List<string> unresolved)
    {
        switch (value)
        {
            case DeclaredValue.Composite composite:
                var members = new JsonObject();

                foreach (var (name, member) in composite.Members)
                {
                    if (ResolveDeclaredValue(member, context, unresolved) is { } resolved)
                        members[name] = resolved;
                }

                return members.Count > 0 ? members : null;

            case DeclaredValue.Leaf leaf:
                return ResolveExpression(leaf.Expression, context, unresolved);

            default:
                return null;
        }
    }

    private static JsonNode? ResolveExpression(
        ValueExpression expression,
        ResolutionContext context,
        List<string> unresolved) => expression switch
        {
            LiteralExpression literal => TryParse(literal.Json),
            ReferenceExpression reference => ReadReference(reference.Reference, context, unresolved),
            TemplateExpression template => Interpolate(template.Text, context, unresolved),
            DerivationExpression derivation => Project(derivation.Name, context),
            SecretExpression secret => VaultReference(secret.Secret, context, unresolved),
            _ => null
        };

    private static JsonObject ObjectOf(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];

        try
        {
            return JsonNode.Parse(json) as JsonObject ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>
    /// <paramref name="over"/> laid on <paramref name="under"/>: merged where both are objects, otherwise replacing it.
    /// </summary>
    private static JsonNode Layer(JsonNode under, JsonNode over)
    {
        if (under is JsonObject underObject && over is JsonObject overObject)
        {
            MergeOver(underObject, overObject);
            return underObject;
        }

        return over;
    }

    /// <summary>
    /// Lays <paramref name="over"/> on <paramref name="under"/>, member by member where both are objects.
    /// </summary>
    private static void MergeOver(JsonObject under, JsonObject over)
    {
        foreach (var (name, value) in over.ToList())
        {
            over.Remove(name);

            if (value is JsonObject overObject && under[name] is JsonObject underObject)
                MergeOver(underObject, overObject);
            else
                under[name] = value;
        }
    }

    private static JsonNode? ResolveOne(
        InputValue value,
        ResolutionContext context,
        List<string> unresolved) => value.Expression is LiteralExpression literal
            ? Parse(literal.Json, value.Name)
            : ResolveExpression(value.Expression, context, unresolved);

    // ── References ──

    private static JsonNode? ReadReference(
        ValueReference reference,
        ResolutionContext context,
        List<string> unresolved)
    {
        var read = reference switch
        {
            ArtifactReference artifact => FromArtifact(artifact.Name, context),
            ContextReference named => FromContext(named.Name, context),
            EnvironmentOutputReference output => FromOutputs(output.Name, context),
            DependencyReference dependency => FromDependency(dependency, context),
            ResolvedInputReference input => FromValues(input.Path, context),
            _ => null
        };

        if (read is null)
            unresolved.Add(reference.ToString());

        return read;
    }

    private static JsonNode? FromArtifact(string path, ResolutionContext context) =>
        context.Artifact is not { } artifact
            ? null
            : path switch
            {
                "repository" => JsonValue.Create(artifact.Repository),
                // A build known only by its digest has no tag, and the digest is not one an image takes.
                "tag" => artifact.Tag is { } tag ? JsonValue.Create(tag) : null,
                "digest" => JsonValue.Create(artifact.Digest),
                _ => null
            };

    private static JsonNode? FromContext(string path, ResolutionContext context)
    {
        // Slot dimensions are an open leaf beside closed names, so they are matched first —
        // `environment.slot.dimensions.country` is not an unknown name.
        const string dimensionsRoot = "environment.slot.dimensions.";

        if (path.StartsWith(dimensionsRoot, StringComparison.Ordinal))
        {
            return context.SlotDimensions.TryGetValue(path[dimensionsRoot.Length..], out var dimension)
                ? JsonValue.Create(dimension)
                : null;
        }

        var subject = context.Subject;

        return path switch
        {
            // Exactly one subject root resolves. A component blueprint reading `resource.name`
            // is naming something that will not be there, and saying so beats resolving to null.
            "component.name" when subject is { IsResource: false } => JsonValue.Create(subject.Name),
            "component.namespace" when subject is { IsResource: false } => JsonValue.Create(subject.Namespace),
            "component.qualifiedName" when subject is { IsResource: false } => JsonValue.Create(subject.QualifiedName),

            "resource.name" when subject is { IsResource: true } => JsonValue.Create(subject.Name),
            "resource.namespace" when subject is { IsResource: true } => JsonValue.Create(subject.Namespace),
            "resource.qualifiedName" when subject is { IsResource: true } => JsonValue.Create(subject.QualifiedName),

            "environment.name" => JsonValue.Create(context.Environment.Name),
            "environment.namespace" => JsonValue.Create(context.Environment.Namespace),
            "environment.qualifiedName" => JsonValue.Create(context.Environment.QualifiedName),
            "environment.type" => JsonValue.Create(context.Environment.Type),
            "environment.stage" => JsonValue.Create(context.Environment.Stage),

            "environment.slot.name" => JsonValue.Create(context.SlotName),

            "target.name" => Value(context.Target?.Name),
            "target.provider" => Value(context.Target?.Provider),
            "target.type" => Value(context.Target?.Type),
            "target.supportsWorkloadIdentity" => context.Target is { } target
                ? JsonValue.Create(target.SupportsWorkloadIdentity)
                : null,

            "spec.version" => Value(context.SpecVersionTag),

            "retention.snapshotBeforeDestroy" => JsonValue.Create(context.SnapshotBeforeDestroy),

            // As tags, by the names the Worker's other marks on Azure and Google use: a tag key there takes no ':'.
            "instance.marks" => context.Mark is { } mark
                ? new JsonObject
                {
                    [InstanceMarkIdentity.InstanceKey] = mark.InstanceId.ToString(),
                    [InstanceMarkIdentity.TypeKey] = mark.Type
                }
                : null,

            // Read by an output mapping only: the release is decided when the work is prepared.
            "release.name" => Value(context.Release?.Name),
            "release.namespace" => Value(context.Release?.Namespace),

            _ => null
        };

        static JsonNode? Value(string? text) => text is null ? null : JsonValue.Create(text);
    }

    /// <summary>A member of the tool step's values, by a dotted path. Null where any segment is absent.</summary>
    private static JsonNode? FromValues(string path, ResolutionContext context)
    {
        if (context.ValuesJson is null || TryParse(context.ValuesJson) is not { } node)
            return null;

        foreach (var segment in path.Split('.'))
        {
            if (node is not JsonObject members || members[segment] is not { } member)
                return null;

            node = member;
        }

        return node.DeepClone();
    }

    private static JsonNode? FromOutputs(string name, ResolutionContext context) =>
        context.EnvironmentOutputs.TryGetValue(name, out var json) ? Parse(json, name) : null;

    private static JsonNode? FromDependency(DependencyReference reference, ResolutionContext context) =>
        context.DependencyOutputs.TryGetValue(reference.Entry, out var outputs)
        && outputs.TryGetValue(reference.Output, out var json)
            ? Parse(json, reference.Output)
            : null;

    // ── Templates ──

    /// <summary>A template renders to a <b>string</b>, whatever its holes hold.</summary>
    /// <remarks>
    /// Otherwise a template that contains only a number would render a number, and the type of a parameter would depend
    /// on the data.
    /// </remarks>
    private static JsonNode? Interpolate(
        string template,
        ResolutionContext context,
        List<string> unresolved,
        bool forOutput = false)
    {
        var rendered = new System.Text.StringBuilder();
        var cursor = 0;
        var complete = true;

        while (cursor < template.Length)
        {
            var open = template.IndexOf("{{", cursor, StringComparison.Ordinal);

            if (open < 0)
                break;

            var close = template.IndexOf("}}", open + 2, StringComparison.Ordinal);

            // Unbalanced braces were refused when the value was written, so reaching one here would
            // mean stored data that no longer parses. Left as literal text rather than thrown on: a
            // deployment is not the place to discover it, and the publish check is.
            if (close < 0)
                break;

            rendered.Append(template, cursor, open - cursor);

            var written = template[(open + 2)..close].Trim();

            if ((forOutput
                    ? ValueVocabulary.TryResolveOutputReference(written, out var reference, out _)
                    : ValueVocabulary.TryResolveReference(written, out reference, out _))
                && ReadReference(reference, context, unresolved) is { } hole)
            {
                rendered.Append(AsText(hole));
            }
            else
            {
                complete = false;

                if (!unresolved.Contains(written, StringComparer.Ordinal))
                    unresolved.Add(written);
            }

            cursor = close + 2;
        }

        if (!complete)
            return null;

        rendered.Append(template, cursor, template.Length - cursor);

        return JsonValue.Create(rendered.ToString());
    }

    /// <summary>A hole's contribution to the surrounding string: its text, never its JSON quoting.</summary>
    private static string AsText(JsonNode node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text)
            ? text
            : node.ToJsonString();

    // ── Derivations ──

    private static JsonNode? Project(string derivation, ResolutionContext context) => derivation switch
    {
        "slotDimensions" => AsObject(context.SlotDimensions),
        _ => throw new OrchestratorDomainException(
            $"'{derivation}' is not a derivation the platform performs. "
            + $"Available: {string.Join(", ", ValueVocabulary.Derivations)}.")
    };

    /// <summary>A slot's dimensions as a JSON object. The values stay strings.</summary>
    private static JsonNode AsObject(IReadOnlyDictionary<string, string> source)
    {
        var projected = new JsonObject();

        foreach (var (key, value) in source.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            projected[key] = JsonValue.Create(value);

        return projected;
    }

    // ── Assembly ──

    /// <summary>
    /// Writes <paramref name="value"/> at <paramref name="name"/>. The name may be a path into the parameter, such as a
    /// member, <c>ingress.host</c>, or a part of a list's item, <c>ports[0].port</c>, so one part is filled without
    /// restating the rest.
    /// </summary>
    private static void Place(JsonObject root, string name, JsonNode value)
    {
        var segments = ValuePath.Parse(name);

        if (segments is not [{ Member: not null }, ..])
            return;

        JsonNode parent = root;

        for (var index = 0; index < segments.Count; index++)
        {
            var segment = segments[index];
            var last = index == segments.Count - 1;

            // What the next step needs to step into. A step that is already a leaf is replaced by an object or a list.
            // The alternative — refusing — would make the order two values were declared in decide whether they are
            // legal, and the schema check at publish is where a genuine conflict belongs.
            JsonNode Container() => segments[index + 1].IsIndex ? new JsonArray() : new JsonObject();

            if (segment.Index is { } at)
            {
                if (parent is not JsonArray list)
                    return;

                while (list.Count <= at)
                    list.Add(null);

                if (last)
                {
                    list[at] = value;
                    return;
                }

                if (list[at] is not (JsonObject or JsonArray) || segments[index + 1].IsIndex != list[at] is JsonArray)
                    list[at] = Container();

                parent = list[at]!;
            }
            else
            {
                if (parent is not JsonObject fields)
                    return;

                if (last)
                {
                    fields[segment.Member!] = value;
                    return;
                }

                if (fields[segment.Member!] is not (JsonObject or JsonArray) || segments[index + 1].IsIndex != fields[segment.Member!] is JsonArray)
                    fields[segment.Member!] = Container();

                parent = fields[segment.Member!]!;
            }
        }
    }

    private static JsonNode Parse(string json, string name) =>
        TryParse(json)
        ?? throw new OrchestratorDomainException($"'{name}': stored value is not JSON — '{json}'.");

    private static JsonNode? TryParse(string json)
    {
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

/// <summary>
/// One object an extract output reads, with its name worked out: what the Worker gets, and the field it walks.
/// </summary>
/// <param name="Output">The output it answers.</param>
public sealed record OutputExtraction(string Output, string ApiVersion, string Kind, string Name, ObjectPath Path);
