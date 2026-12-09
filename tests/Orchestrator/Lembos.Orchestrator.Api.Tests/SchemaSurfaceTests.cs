using System.Reflection;
using System.Text.RegularExpressions;
using HotChocolate;
using HotChocolate.Execution;
using HotChocolate.Types;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.GraphQL;
using Lembos.Orchestrator.GraphQL.Announcements;
using Lembos.Orchestrator.GraphQL.Automation.Workflows;
using Lembos.Orchestrator.GraphQL.Execution;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Path = System.IO.Path;

namespace Lembos.Orchestrator.Api.Tests;

/// <summary>
/// What the schema is allowed to leave out, and what it may never leave out.
/// </summary>
/// <remarks>
/// This replaces <c>EndpointSurfaceTests</c>, and it exists for the same reason. The HTTP surface was
/// derived by reflection over the contracts, so an operation nobody had exposed was impossible to have —
/// adding a command made it reachable. A hand-authored schema gives that up, and ADR009 states the hazard
/// precisely: an omission is invisible, because an unreachable command looks exactly like a command nobody
/// has called yet.
/// <para>
/// So the omissions are written down. <c>PendingOperations.txt</c> lists every contract with no field yet,
/// and it is checked in both directions — a contract that is neither exposed nor listed fails, and a listed
/// contract that <em>is</em> exposed fails as a stale entry. Exposing an operation means deleting its line
/// in the same change, and adding a contract means either exposing it or saying out loud that you did not.
/// </para>
/// <para>
/// The list shrinking to nothing is the definition of done for the schema sweep. It is a file rather than a
/// failing test so that the suite stays green while the sweep runs — a permanently red build hides every
/// other regression for as long as it is red, which over three hundred operations is a long time.
/// </para>
/// </remarks>
[TestClass]
public class SchemaSurfaceTests
{
    private static readonly Assembly ApplicationAssembly =
        Application.DependencyInjection.ApplicationAssembly;
    private static readonly Assembly SchemaAssembly =
        GraphQL.DependencyInjection.SchemaAssembly;

    /// <summary>Every command and query the Application layer defines.</summary>
    private static IReadOnlyList<Type> Contracts { get; } =
    [
        .. ApplicationAssembly.GetExportedTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false })
            .Where(type => typeof(ICommand).IsAssignableFrom(type) || typeof(IQuery).IsAssignableFrom(type))
            .OrderBy(type => type.Name, StringComparer.Ordinal)
    ];

    /// <summary>Every resolver method in the schema assembly, with whatever it declares about itself.</summary>
    private static IReadOnlyList<MethodInfo> Resolvers { get; } =
    [
        .. SchemaAssembly.GetTypes()
            .Where(type => type.GetCustomAttributes().Any(attribute =>
                attribute is QueryTypeAttribute or MutationTypeAttribute
                || attribute.GetType().Name.StartsWith("ObjectTypeAttribute", StringComparison.Ordinal)))
            .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
    ];

    private static IReadOnlyList<(MethodInfo Method, Type Request)> Operations { get; } =
    [
        .. Resolvers
            .Select(method => (Method: method, Operation: method.GetCustomAttributes()
                .OfType<IOperationField>()
                .FirstOrDefault()))
            .Where(pair => pair.Operation is not null)
            .Select(pair => (pair.Method, pair.Operation!.RequestType))
    ];

    // Why: this is the whole point of the attribute. Two fields dispatching the same command is two ways to
    // do one thing, and the second is invariably the one nobody maintains. One field of an interface, resolved by each
    // type that implements it, is still one field.
    [TestMethod]
    public void NoContractIsExposedTwice()
    {
        var duplicates = Operations
            .GroupBy(operation => operation.Request)
            .Where(group => group.Count() > 1 && !IsOneInterfaceField(group.Select(operation => operation.Method).ToList()))
            .Select(group => $"{group.Key.Name} -> {string.Join(", ", group.Select(o => o.Method.Name))}")
            .ToList();

        Assert.IsEmpty(duplicates, $"Exposed more than once: {string.Join("; ", duplicates)}");
    }

    // Why: an [Operation<T>] naming something that is not a contract compiles, and produces a field that
    // cannot dispatch. The generic constraint only requires a class.
    [TestMethod]
    public void EveryOperationNamesARealContract()
    {
        var strays = Operations
            .Where(operation => !Contracts.Contains(operation.Request))
            .Select(operation => $"{operation.Method.Name} -> {operation.Request.Name}")
            .ToList();

        Assert.IsEmpty(strays, $"Not commands or queries: {string.Join("; ", strays)}");
    }

    // Why: the replacement for "every contract gets a route". A contract that is neither exposed nor listed
    // is one somebody forgot, and forgetting is silent.
    [TestMethod]
    public void EveryContractIsExposedOrDeclaredPending()
    {
        // Exposed in the schema, or over the endpoint Terraform's http backend speaks for the state Lembos keeps.
        var exposed = Operations.Select(operation => operation.Request.Name)
            .Concat(StateEndpoint.Requests.Select(request => request.Name))
            .ToHashSet(StringComparer.Ordinal);
        var pending = ReadPendingOperations();

        var unaccounted = Contracts
            .Select(contract => contract.Name)
            .Where(name => !exposed.Contains(name) && !pending.Contains(name))
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.IsEmpty(
            unaccounted,
            $"Neither exposed in the schema nor listed in PendingOperations.txt: {string.Join(", ", unaccounted)}");
    }

    // Why: without this the list would only ever grow. An entry left behind after its field was written
    // turns the file into a lie, and the lie is what would let a later omission hide in it.
    [TestMethod]
    public void PendingOperationsHasNoStaleEntries()
    {
        // Exposed in the schema, or over the endpoint Terraform's http backend speaks for the state Lembos keeps.
        var exposed = Operations.Select(operation => operation.Request.Name)
            .Concat(StateEndpoint.Requests.Select(request => request.Name))
            .ToHashSet(StringComparer.Ordinal);
        var contracts = Contracts.Select(contract => contract.Name).ToHashSet(StringComparer.Ordinal);
        var pending = ReadPendingOperations();

        var alreadyExposed = pending.Where(exposed.Contains).Order(StringComparer.Ordinal).ToList();
        var unknown = pending.Where(name => !contracts.Contains(name)).Order(StringComparer.Ordinal).ToList();

        Assert.IsEmpty(
            alreadyExposed,
            $"Listed as pending but already in the schema — delete these lines: {string.Join(", ", alreadyExposed)}");

        Assert.IsEmpty(
            unknown,
            $"Listed as pending but no such contract exists: {string.Join(", ", unknown)}");
    }

    // Why: a type inheriting an interface's resolver does not inherit its @authorize, so a field an interface declares
    // and a type leaves to it is served to anyone. Each type resolves every such field itself, with its own permission.
    [TestMethod]
    public void EveryInterfaceFieldIsResolvedByEachTypeImplementingIt()
    {
        var objectTypes = SchemaAssembly.GetTypes()
            .Select(type => (Node: type, Model: ModelOf(type, "ObjectTypeAttribute")))
            .Where(pair => pair.Model is not null)
            .ToList();

        var inherited = SchemaAssembly.GetTypes()
            .Select(type => (Node: type, Model: ModelOf(type, "InterfaceTypeAttribute")))
            .Where(pair => pair.Model is not null)
            .SelectMany(pair => pair.Node
                .GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .SelectMany(field => objectTypes
                    .Where(type => pair.Model!.IsAssignableFrom(type.Model))
                    .Where(type => type.Node.GetMethod(
                        field.Name, BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly) is null)
                    .Select(type => $"{type.Node.Name}.{field.Name}")))
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.IsEmpty(
            inherited,
            "Fields a type leaves to its interface's resolver, which carries no permission — declare them on the type: "
            + string.Join(", ", inherited));
    }

    /// <summary>
    /// Whether <paramref name="methods"/> resolve one field an interface declares, once on each type implementing it —
    /// the interface's own resolver serving none of them (<see cref="EveryInterfaceFieldIsResolvedByEachTypeImplementingIt"/>).
    /// </summary>
    private static bool IsOneInterfaceField(IReadOnlyList<MethodInfo> methods)
    {
        var models = methods.Select(method => ModelOf(method.DeclaringType!, "ObjectTypeAttribute")).ToList();

        if (methods.Select(method => method.Name).Distinct().Count() != 1 || models.Any(model => model is null)
            || models.Distinct().Count() != models.Count)
        {
            return false;
        }

        return SchemaAssembly.GetTypes()
            .Where(type => ModelOf(type, "InterfaceTypeAttribute") is { } model && models.All(model.IsAssignableFrom!))
            .Any(type => type.GetMethod(
                methods[0].Name, BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly) is not null);
    }

    /// <summary>The model a schema class describes, through its <c>[ObjectType&lt;T&gt;]</c> or <c>[InterfaceType&lt;T&gt;]</c>.</summary>
    private static Type? ModelOf(Type node, string attribute) =>
        node.GetCustomAttributes()
            .FirstOrDefault(each => each.GetType().Name.StartsWith(attribute, StringComparison.Ordinal)
                                    && each.GetType().IsGenericType)
            ?.GetType().GetGenericArguments()[0];

    // Why: a resolver carries no permission unless someone says so, and a nested field reaching a read store
    // through a DataLoader runs no pipeline behavior that would supply one.
    [TestMethod]
    public void EveryResolverDeclaresItsPermission()
    {
        var ungated = Resolvers
            .Where(method => !method.GetCustomAttributes().OfType<IOperationField>().Any())
            .Where(method => method.GetCustomAttribute<FieldPermissionAttribute>() is null)
            .Select(method => $"{method.DeclaringType?.Name}.{method.Name}")
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.IsEmpty(
            ungated,
            "Resolvers with neither [Operation<T>] nor [FieldPermission]. A root field takes its permission "
            + $"from its contract; anything else has to state one: {string.Join(", ", ungated)}");
    }

    // Why: the reflection checks above prove the attributes are present; this proves they reach the schema.
    // A directive that is configured but not applied looks identical in source and gates nothing.
    //
    // Subscriptions are in the list for a sharper reason than symmetry. A subscription is the one root field
    // that keeps yielding after the request that opened it is over, so an ungated one is not a leak of a
    // single answer but a tap that stays open.
    [TestMethod]
    public async Task EveryRootFieldCarriesAnAuthorizeDirective()
    {
        var schema = await BuildSchemaAsync(PublicSurface.InternalSchema);

        var roots = new[] { schema.QueryType, schema.MutationType, schema.SubscriptionType }
            .Where(type => type is not null)
            .SelectMany(type => type!.Fields)
            .Where(field => !field.Name.StartsWith("__", StringComparison.Ordinal));

        var ungated = roots
            .Where(field => !field.Directives.Any(directive =>
                directive.Name.Equals("authorize", StringComparison.OrdinalIgnoreCase)))
            .Select(field => field.Name)
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.IsEmpty(ungated, $"Root fields with no @authorize: {string.Join(", ", ungated)}");
    }

    // Why: a subscription has no end of its own. The topic never completes, so the request serving it never
    // completes, and ASP.NET's graceful shutdown waits for in-flight requests — one open subscription is
    // enough to make this service refuse to stop until its timeout. What that looked like was every rebuild
    // taking eighteen seconds and then reporting "failed to stop resource", and it would do the same to a
    // rolling deploy.
    //
    // The fix is that each subscription subscribes explicitly and links the application's stopping token, so
    // [Topic] — which hands the plumbing a stream nobody can cancel — must not come back.
    [TestMethod]
    public void EverySubscriptionSubscribesExplicitlySoItCanBeEndedAtShutdown()
    {
        var fields = typeof(ExecutionSubscriptions).Assembly
            .GetTypes()
            .Where(type => type.GetCustomAttribute<ExtendObjectTypeAttribute>()?.Name == OperationTypeNames.Subscription)
            .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Static))
            .Where(method => method.GetCustomAttribute<SubscribeAttribute>() is not null)
            .ToList();

        Assert.IsNotEmpty(fields, "No subscription fields were found; this guard has nothing to check.");

        var implicitlySubscribed = fields
            .Where(field =>
                field.GetCustomAttribute<TopicAttribute>() is not null
                || field.GetCustomAttribute<SubscribeAttribute>()!.With is null)
            .Select(field => field.Name)
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.IsEmpty(
            implicitlySubscribed,
            "These subscriptions leave the stream to the [Topic] plumbing, which cannot be ended when the "
            + $"host stops: {string.Join(", ", implicitlySubscribed)}. Subscribe with an explicit method "
            + "that links IHostApplicationLifetime.ApplicationStopping.");
    }

    // Why: a topic is an agreement between a publisher and a subscriber. Both sides now resolve it through
    // the same function, so they cannot disagree by construction — this asserts that they still do, because
    // the way that breaks is somebody writing the string out again on one side.
    [TestMethod]
    public void ThePublishedTopicIsTheOneTheSubscriptionListensOn()
    {
        var groupExecutionId = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var entityId = Guid.Parse("66666666-7777-8888-9999-aaaaaaaaaaaa");

        Assert.AreEqual($"execution-log-{groupExecutionId}", TopicExecutionLogChannel.TopicFor(groupExecutionId));

        Assert.AreEqual($"entity-activity-{entityId}", TopicEntityActivityChannel.TopicFor(entityId, null));
        Assert.AreEqual("entity-activity-type-component", TopicEntityActivityChannel.TopicFor(null, "component"));
    }

    // Why: the schemas are what clients are generated from — the public one by anybody, from its copy in contracts/,
    // and both by the platform's own client project. CI re-exports and diffs, but that fails after a push; this fails
    // on the machine that made the change.
    [TestMethod]
    [DataRow(null, "src/Orchestrator/Lembos.Orchestrator.GraphQL.Client/Public/schema.graphql")]
    [DataRow(PublicSurface.ContractSchema, "contracts/orchestrator.schema.graphql")]
    [DataRow(PublicSurface.InternalSchema, "src/Orchestrator/Lembos.Orchestrator.GraphQL.Client/Internal/schema.graphql")]
    public async Task TheExportedSchemaMatchesTheBuiltSchema(string? schemaName, string file)
    {
        var schema = await BuildSchemaAsync(schemaName);
        var exported = await File.ReadAllTextAsync(
            Path.Combine(RepositoryRoot(), file), TestContext.CancellationToken);

        Assert.AreEqual(
            Normalize(exported),
            Normalize(schema.ToString()),
            $"{file} is out of date. Run ./scripts/export-schema.sh.");
    }

    // Why: the public schema is the contract the community builds against. A field needing an internal permission
    // there is one nobody outside the platform can ever call, published as if they could — and a promise to keep it
    // that the Worker's next change would break (ADR009).
    [TestMethod]
    public async Task ThePublicSchema_HasNothingInternal()
    {
        var schema = await BuildSchemaAsync();

        var internalFields = schema.Types
            .OfType<IObjectTypeDefinition>()
            .SelectMany(type => type.Fields.Select(field => (Type: type, Field: field)))
            .Where(entry => entry.Field.Directives.Any(directive =>
                directive.Name.Equals("authorize", StringComparison.OrdinalIgnoreCase)
                && directive.ToString() is { } printed
                && printed.Contains($"permission:{InternalPermissionNames.Scope}:", StringComparison.Ordinal)))
            .Select(entry => $"{entry.Type.Name}.{entry.Field.Name}")
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.IsEmpty(internalFields, $"Internal fields in the public schema: {string.Join(", ", internalFields)}");
        Assert.IsNull(schema.SubscriptionType, "The public schema has subscriptions; every one is the platform's own.");
    }

    // Why: an interface keeps every type that implements it reachable. A payload only internal mutations return, made a
    // Payload, would stay in the public schema with the access and session types it holds — secrets' shapes in the
    // contract — though no public field returns it (ADR009).
    [TestMethod]
    public async Task ThePublicSchema_HasOnlyThePayloadsItsMutationsReturn()
    {
        var schema = await BuildSchemaAsync();

        var returned = schema.MutationType!.Fields.Select(field => field.Type.NamedType().Name).ToHashSet();
        var stranded = schema.Types
            .OfType<IObjectTypeDefinition>()
            .Where(type => type.Implements.Any(implemented => implemented.Name == "Payload") && !returned.Contains(type.Name))
            .Select(type => type.Name)
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.IsEmpty(stranded, $"Payloads no public mutation returns: {string.Join(", ", stranded)}");
        Assert.IsFalse(schema.Types.Any(type => type.Name == "InternalPayload"), "The public schema reaches InternalPayload.");
    }

    // Why: a field shaped for one of the Portal's screens is outside the API's promise. Published in the contract, a
    // client would build on it, and the next change to that screen would break the client (ADR009).
    [TestMethod]
    public async Task TheContract_LeavesOutThePortalsFields()
    {
        var publicSchema = await BuildSchemaAsync();
        var contract = await BuildSchemaAsync(PublicSurface.ContractSchema);

        var portal = publicSchema.Types
            .OfType<IObjectTypeDefinition>()
            .SelectMany(type => type.Fields
                .Where(field => field.Directives.Any(directive =>
                    directive.Name == "tag" && directive.ToString()!.Contains($"\"{PortalOnlyAttribute.Tag}\"", StringComparison.Ordinal)))
                .Select(field => (Type: type.Name, Field: field.Name)))
            .ToList();
        var published = portal
            .Where(entry => contract.Types.OfType<IObjectTypeDefinition>()
                .Any(type => type.Name == entry.Type && type.Fields.Any(field => field.Name == entry.Field)))
            .Select(entry => $"{entry.Type}.{entry.Field}")
            .ToList();

        Assert.IsNotEmpty(portal, "No field carries the portal tag, so this test proves nothing.");
        Assert.IsEmpty(published, $"Portal fields in the contract: {string.Join(", ", published)}");
    }

    // Why: the contract's descriptions are the code's doc comments. Naming conventions built without the XML
    // documentation provider read none from the Application, Domain and Core assemblies, and the schema still built,
    // only without them. A citation such as "(ADR013)" is for this repository's readers, and a client cannot open it.
    [TestMethod]
    public async Task TheContract_CarriesTheDocComments_WithoutTheirAdrCitations()
    {
        var contract = await BuildSchemaAsync(PublicSurface.ContractSchema);

        var fromApplication = contract.Types.First(type => type.Name == "ReadinessSection");
        var citations = Regex.Matches(contract.ToString(), @"ADR\d{3}").Select(match => match.Value).Distinct().ToList();

        Assert.IsFalse(string.IsNullOrWhiteSpace(fromApplication.Description),
            "ReadinessSection, an Application record, has no description: the doc files are not being read.");
        Assert.IsEmpty(citations, $"ADR citations in the contract's descriptions: {string.Join(", ", citations)}");
    }

    // Why: the other half. The internal schema is everything the platform's machines may be served, the public
    // operations included — a Worker reading a run reads it through the same query a person does.
    [TestMethod]
    public async Task TheInternalSchema_HasEverythingThePublicOneHas()
    {
        var publicSchema = await BuildSchemaAsync();
        var internalSchema = await BuildSchemaAsync(PublicSurface.InternalSchema);

        var missing = new[] { (publicSchema.QueryType, internalSchema.QueryType), (publicSchema.MutationType, internalSchema.MutationType!) }
            .SelectMany(pair => pair.Item1!.Fields
                .Where(field => !pair.Item2!.Fields.Any(candidate => candidate.Name == field.Name))
                .Select(field => $"{pair.Item1.Name}.{field.Name}"))
            .ToList();

        Assert.IsEmpty(missing, $"Public fields the internal schema lacks: {string.Join(", ", missing)}");
        Assert.IsNotNull(internalSchema.SubscriptionType);
    }

    public TestContext TestContext { get; set; } = null!;

    /// <summary>
    /// Composes the schema the way the host does, minus the things a schema does not need: no database, no
    /// authentication, no HTTP. Building the schema is composition rather than execution, so nothing here
    /// reaches a resolver.
    /// </summary>
    /// <param name="schemaName">The internal schema's name, or null for the public one.</param>
    private static async Task<ISchemaDefinition> BuildSchemaAsync(string? schemaName = null)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddLogging();
        builder.Services.AddAuthorization();
        builder.Services.AddOrchestratorApplication();
        builder.AddOrchestratorGraphQL();

        using var host = builder.Build();
        var executor = await host.Services
            .GetRequiredService<IRequestExecutorProvider>()
            .GetExecutorAsync(schemaName);

        return executor.Schema;
    }

    private static IReadOnlySet<string> ReadPendingOperations() =>
        File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "PendingOperations.txt"))
            .Select(line => line.Trim())
            .Where(line => line.Length > 0 && !line.StartsWith('#'))
            .ToHashSet(StringComparer.Ordinal);

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Lembos.slnx")))
            directory = directory.Parent;

        return directory?.FullName
            ?? throw new InvalidOperationException("Could not locate the repository root from the test output.");
    }

    private static string Normalize(string schema) =>
        schema.ReplaceLineEndings("\n").TrimEnd();
}
