using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

/// <summary>
/// One value an author supplies for a blueprint parameter: the property it fills, and the
/// <see cref="ValueExpression"/> that gives it.
/// </summary>
/// <remarks>
/// An entity with a table of its own, not a converted column, because "what references this entry" must be an indexed
/// lookup. A column that holds a serialised collection cannot be indexed on a field inside it (see ADR014).
/// </remarks>
public class InputValue : Entity
{
    /// <summary>The spec version or environment version this belongs to.</summary>
    public Guid OwnerVersionId { get; private set; }

    /// <summary>
    /// The schema property this fills, or a dotted path within one. <c>ingress.host</c> fills one member of an
    /// object-typed parameter without restating the rest of it.
    /// </summary>
    public string Name { get; private set; } = null!;

    public ValueExpression Expression => _expression ??= this switch
    {
        { _literalJson: { } json } => new LiteralExpression(json),
        { _referenceScope: { } scope } => new ReferenceExpression(
            ValueReference.FromColumns(scope, _referenceName!, _referenceEntry)),
        { _template: { } template } => new TemplateExpression(template),
        { _derived: { } derived } => new DerivationExpression(derived),
        { _secretVaultPath: { } vaultPath } => new SecretExpression(
            new SecretReference(vaultPath, _secretKey!, _secretVaultVersion)),
        _ => throw new InvalidOperationException($"'{Name}': a stored input value says nothing.")
    };

    private ValueExpression? _expression;

    // The expression as the columns a row stores it in, those of one case set. A reference is three — its scope, the name
    // it reads there, and for a dependency the entry, which is indexed: what makes "which spec versions read this entry" a
    // lookup.
    private string? _literalJson;
    private ValueReferenceScope? _referenceScope;
    private string? _referenceName;
    private EntityRef? _referenceEntry;
    private string? _template;
    private string? _derived;
    private string? _secretVaultPath;
    private string? _secretKey;
    private string? _secretVaultVersion;

    // EF Core
    protected InputValue() { }

    private InputValue(string name, ValueExpression expression)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new OrchestratorDomainException("An input value must name the property it fills.");

        Id = Guid.CreateVersion7();
        Name = name.Trim();
        _expression = expression ?? throw new OrchestratorDomainException($"'{Name}': an input value says how it is supplied.");

        switch (expression)
        {
            case LiteralExpression literal:
                _literalJson = literal.Json;
                break;
            case ReferenceExpression { Reference.Columns: var (scope, path, entry) }:
                (_referenceScope, _referenceName, _referenceEntry) = (scope, path, entry);
                break;
            case TemplateExpression template:
                _template = template.Text;
                break;
            case DerivationExpression derivation:
                _derived = derivation.Name;
                break;
            case SecretExpression { Secret: var secret }:
                (_secretVaultPath, _secretKey, _secretVaultVersion) = (secret.VaultPath, secret.Key, secret.VaultVersion);
                break;
        }
    }

    public static InputValue Of(string name, ValueExpression expression) => new(name, expression);

    /// <summary>
    /// The same value under another name. A merge that moves a list item answers it with this at its new place:
    /// <c>ports[1].port</c> becomes <c>ports[3].port</c>.
    /// </summary>
    internal InputValue Renamed(string name) => new(name, Expression);

    /// <summary>A value written out, as JSON. Refuses text that is not JSON at all.</summary>
    public static InputValue Literal(string name, string json) =>
        Answered(name, () => new LiteralExpression(json));

    public static InputValue From(string name, ValueReference reference) =>
        Answered(name, () => new ReferenceExpression(reference));

    /// <summary>A string with holes. Each hole must be a reference that is valid on its own.</summary>
    public static InputValue FromTemplate(string name, string template) =>
        Answered(name, () => new TemplateExpression(template));

    public static InputValue FromDerivation(string name, string derived) =>
        Answered(name, () => new DerivationExpression(derived));

    /// <summary>
    /// A secret the module mounts. Its vault path may interpolate the vocabulary, so one value can name a secret per
    /// environment.
    /// </summary>
    public static InputValue FromSecret(string name, SecretReference secret) =>
        Answered(name, () => new SecretExpression(secret));

    private static InputValue Answered(string name, Func<ValueExpression> answer) =>
        new(name, RefusalWording.For($"'{name}'", answer));

    /// <summary>The catalogue entry this reads from, if it reads from one.</summary>
    public EntityRef? DependencyTarget => _referenceEntry;

    public override string ToString() =>
        Expression is TemplateExpression template ? $"{Name} = \"{template}\"" : $"{Name} = {Expression}";

    internal void AssignOwner(Guid ownerVersionId) => OwnerVersionId = ownerVersionId;

    /// <summary>The same value as a new row, for a version started from this one.</summary>
    internal InputValue Copy() => new(Name, Expression);
}
