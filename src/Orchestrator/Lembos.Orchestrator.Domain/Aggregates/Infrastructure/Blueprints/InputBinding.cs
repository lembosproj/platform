using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

/// <summary>
/// Where one of a blueprint's inputs, or one member of it, comes from: the side that provides it, what the blueprint
/// answers there, or both (ADR014).
/// </summary>
/// <remarks>
/// The answer is a <see cref="ValueExpression"/>, as an <see cref="InputValue"/> is, so the resolver reads both with
/// one parser. Each member path is its own binding, so one member can be bound, unbound or given another provider
/// without restating its siblings.
/// </remarks>
public sealed record InputBinding
{
    /// <summary>The member this answers, dotted and relative to the input — empty for the input itself.</summary>
    public string Path { get; }

    /// <summary>
    /// What the blueprint answers here, or null where a side alone supplies it. It never reads a dependency, because a
    /// blueprint cannot know which entry an author means.
    /// </summary>
    public ValueExpression? Expression { get; }

    /// <summary>
    /// The side permitted to supply this path, or null for nobody. With an answer, the answer is a default that this
    /// side may move.
    /// </summary>
    public InputProvider? Provider { get; }

    /// <summary>
    /// Every binding is made here, including one read back from storage, so its rules are checked however it arrives.
    /// </summary>
    public InputBinding(string path, ValueExpression? expression = null, InputProvider? provider = null)
    {
        Path = NormalizePath(path);

        if (provider is { } side && !Enum.IsDefined(side))
            throw new OrchestratorDomainException($"{Describe(path)}: unknown provider '{side}'.");

        if (expression?.Reads.OfType<DependencyReference>().FirstOrDefault() is { } dependency)
        {
            throw new OrchestratorDomainException(
                $"{Describe(path)} reads {dependency}, and a blueprint cannot know which entry an author means. "
                + "Leave it to a provider, whose author names the entry.");
        }

        Expression = expression;
        Provider = provider;
    }

    /// <summary>A path a side supplies, with nothing the blueprint answers for it.</summary>
    public static InputBinding Supplied(string path, InputProvider provider) => new(path, provider: provider);

    /// <summary>The same answer, supplied by <paramref name="provider"/> — or by nobody.</summary>
    public InputBinding WithProvider(InputProvider? provider) => new(Path, Expression, provider);

    public static InputBinding Literal(string path, string json) =>
        Answered(path, () => new LiteralExpression(json));

    /// <summary>A reference as an author writes it — <c>artifact.tag</c>, <c>environment.slot.name</c>.</summary>
    public static InputBinding Read(string path, string written)
    {
        if (!ValueVocabulary.TryResolveReference(written, out var reference, out var error))
            throw new OrchestratorDomainException($"{Describe(path)}: {error}");

        return new InputBinding(path, new ReferenceExpression(reference));
    }

    public static InputBinding FromTemplate(string path, string template) =>
        Answered(path, () => new TemplateExpression(template));

    public static InputBinding FromDerivation(string path, string derived) =>
        Answered(path, () => new DerivationExpression(derived));

    /// <summary>A secret the module mounts, at a vault path that may interpolate the vocabulary.</summary>
    public static InputBinding FromSecret(string path, SecretReference secret) =>
        Answered(path, () => new SecretExpression(secret));

    private static InputBinding Answered(string path, Func<ValueExpression> answer) =>
        new(path, RefusalWording.For(Describe(path), answer));

    /// <summary>
    /// The expression as an author writes it, for a reader; empty where the blueprint answers nothing.
    /// </summary>
    public string Written => Expression?.ToString() ?? string.Empty;

    public override string ToString() =>
        $"{(Path.Length == 0 ? "." : Path)}={Written}{(Provider is { } provider ? $"@{provider}" : string.Empty)}";

    private static string NormalizePath(string? path)
    {
        var trimmed = (path ?? string.Empty).Trim();

        if (trimmed.Length > 0 && trimmed.Split('.').Any(segment => segment.Length == 0))
            throw new OrchestratorDomainException($"'{trimmed}' is not a member path: a segment is empty.");

        return trimmed;
    }

    private static string Describe(string? path) =>
        string.IsNullOrWhiteSpace(path) ? "The input's value" : $"'{path.Trim()}'";
}
