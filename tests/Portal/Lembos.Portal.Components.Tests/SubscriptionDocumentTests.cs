using HotChocolate.Language;
using Lembos.Portal.Components.Shared;

namespace Lembos.Portal.Components.Tests;

/// <summary>
/// The Portal's two subscription documents, checked against the schema they are sent to.
/// </summary>
/// <remarks>
/// <b>The one path in the Portal the compiler does not cover.</b> Every other call to the Orchestrator
/// goes through Strawberry Shake, so a renamed field or argument breaks the build. These two are
/// hand-written strings — Strawberry Shake's subscription transport is a pooled WebSocket, and the Portal
/// sends them over Server-Sent Events as its watcher — and a stale one fails the way a subscription always
/// fails: it stays open and never yields. Checked against the internal schema, the only one with
/// subscriptions (ADR009).
/// <para>
/// So this parses them the way the server will, and asserts every field and argument they name is on the
/// committed schema. It is the guard that would have caught renaming <c>onEnvironmentActivity</c>.
/// </para>
/// </remarks>
[TestClass]
public class SubscriptionDocumentTests
{
    [TestMethod]
    [DataRow(nameof(ExecutionLogStream))]
    [DataRow(nameof(EntityActivityStream))]
    public void TheDocumentSelectsOnlyFieldsTheSchemaHas(string stream)
    {
        var document = stream switch
        {
            nameof(ExecutionLogStream) => ExecutionLogStream.Document,
            nameof(EntityActivityStream) => EntityActivityStream.Document,
            _ => throw new ArgumentOutOfRangeException(nameof(stream))
        };

        var schema = Utf8GraphQLParser.Parse(File.ReadAllText(SchemaPath()));
        var operation = Utf8GraphQLParser.Parse(document)
            .Definitions.OfType<OperationDefinitionNode>().Single();

        Assert.AreEqual(OperationType.Subscription, operation.Operation);

        var subscription = ObjectType(schema, "Subscription");
        var root = operation.SelectionSet.Selections.OfType<FieldNode>().Single();

        var field = subscription.Fields.SingleOrDefault(candidate => candidate.Name.Value == root.Name.Value)
            ?? throw new AssertFailedException(
                $"'{stream}' subscribes to '{root.Name.Value}', which the schema does not have.");

        // Arguments, because a renamed one fails exactly like a renamed field and is easier to miss:
        // environmentId became scopeId without a single compiler error.
        foreach (var argument in root.Arguments)
        {
            Assert.Contains(
                declared => declared.Name.Value == argument.Name.Value, field.Arguments,
                $"'{stream}' passes '{argument.Name.Value}' to '{root.Name.Value}', "
                + "which does not declare it.");
        }

        foreach (var declared in field.Arguments.Where(a => a is { Type: NonNullTypeNode, DefaultValue: null }))
        {
            Assert.Contains(
                passed => passed.Name.Value == declared.Name.Value, root.Arguments,
                $"'{root.Name.Value}' requires '{declared.Name.Value}' and '{stream}' does not pass it.");
        }

        var payload = ObjectType(schema, Unwrap(field.Type));

        foreach (var selected in root.SelectionSet!.Selections.OfType<FieldNode>())
        {
            Assert.Contains(
                candidate => candidate.Name.Value == selected.Name.Value, payload.Fields,
                $"'{stream}' selects '{selected.Name.Value}', which '{payload.Name.Value}' does not have.");
        }
    }

    private static ObjectTypeDefinitionNode ObjectType(DocumentNode schema, string name) =>
        schema.Definitions.OfType<ObjectTypeDefinitionNode>()
            .SingleOrDefault(type => type.Name.Value == name)
        ?? throw new AssertFailedException($"The schema has no type '{name}'.");

    /// <summary>The named type behind any number of list and non-null wrappers.</summary>
    private static string Unwrap(ITypeNode type) => type switch
    {
        NonNullTypeNode nonNull => Unwrap(nonNull.Type),
        ListTypeNode list => Unwrap(list.Type),
        NamedTypeNode named => named.Name.Value,
        _ => throw new AssertFailedException($"Unrecognised type node '{type}'.")
    };

    /// <summary>
    /// The committed internal schema, found by walking up to the repository root.
    /// </summary>
    /// <remarks>
    /// The committed copy rather than one composed here, deliberately: what these documents are sent to is
    /// whatever the Orchestrator exposes, and the committed file is what the Worker's client is generated from.
    /// <c>SchemaSurfaceTests</c> is what keeps that file honest about the running schema.
    /// </remarks>
    private static string SchemaPath()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "contracts")))
            directory = directory.Parent;

        Assert.IsNotNull(directory, "Could not find the repository root from the test output directory.");

        return Path.Combine(
            directory.FullName, "src", "Orchestrator", "Lembos.Orchestrator.GraphQL.Client", "Internal", "schema.graphql");
    }
}
