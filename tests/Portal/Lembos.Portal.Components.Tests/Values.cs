using Lembos.Orchestrator.GraphQL.Client;

namespace Lembos.Portal.Components.Tests;

/// <summary>
/// Read values and bindings of each case, as the client hands them to the Portal: an expression is the generated type
/// of its case's fragment, found by <see cref="Stub.ForShape{TOwner, TShape}"/>.
/// </summary>
internal static class Values
{
    public static IInputValueFields Literal(string name, string json) =>
        Value(name, Expression<IInputValueFields, ILiteralExpressionFields>(new { Json = json, Written = json }));

    public static IInputValueFields Template(string name, string text) =>
        Value(name, Expression<IInputValueFields, ITemplateExpressionFields>(new { Text = text, Written = text }));

    public static IInputValueFields Secret(string name, string vaultPath, string key, string? version = null) =>
        Value(name, SecretOf<IInputValueFields>(vaultPath, key, version));

    public static IInputValueFields Dependency(string name, string entryType, Guid entryId, string output) =>
        Value(name, DependencyOf<IInputValueFields>(entryType, entryId, output));

    /// <summary>A binding at <paramref name="path"/>, the side that supplies it, and what the blueprint answers there.</summary>
    public static IInputBindingFields Binding(string path, string? provider = null, object? expression = null) =>
        Stub.Of<IInputBindingFields>(new { Path = path, Provider = provider, Expression = expression });

    /// <summary>A binding's answer that reads <paramref name="written"/> — <c>environment.outputs.tier</c>.</summary>
    public static object Reads(string written) =>
        Expression<IInputBindingFields, IReferenceExpressionFields>(new
        {
            Written = written,
            Reference = Stub.For<IReferenceExpressionFields>("Reference", new { Written = written })
        });

    public static object LiteralAnswer(string json) =>
        Expression<IInputBindingFields, ILiteralExpressionFields>(new { Json = json, Written = json });

    private static IInputValueFields Value(string name, object expression) =>
        Stub.Of<IInputValueFields>(new { Name = name, Expression = expression });

    private static object Expression<TOwner, TShape>(object values) => Stub.ForShape<TOwner, TShape>("Expression", values);

    private static object SecretOf<TOwner>(string vaultPath, string key, string? version)
    {
        var written = $"secret:{vaultPath}#{key}{(version is null ? "" : $"@{version}")}";

        return Expression<TOwner, ISecretExpressionFields>(new
        {
            Written = written,
            Secret = Stub.For<ISecretExpressionFields>("Secret", new { VaultPath = vaultPath, Key = key, Version = version })
        });
    }

    private static object DependencyOf<TOwner>(string entryType, Guid entryId, string output)
    {
        var written = $"from:{entryType}:{entryId}:{output}";

        return Expression<TOwner, IReferenceExpressionFields>(new
        {
            Written = written,
            Reference = Stub.ForShape<IReferenceExpressionFields, IDependencyReferenceFields>(
                "Reference", new { Written = written, EntryType = entryType, EntryId = entryId, Output = output })
        });
    }
}
