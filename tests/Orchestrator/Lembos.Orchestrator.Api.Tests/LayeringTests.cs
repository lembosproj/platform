using System.Reflection;

namespace Lembos.Orchestrator.Api.Tests;

/// <summary>
/// The Orchestrator's layers (ADR008), checked against what each assembly actually compiles against.
/// </summary>
/// <remarks>
/// Project references only say what a layer <em>may</em> reach, and reach is transitive: GraphQL references
/// Application, which references the domain, so nothing stopped the schema naming a domain type, and nothing
/// stopped the Application layer taking Entity Framework through the trigger package. An assembly's own
/// reference list is narrower — it names only the assemblies whose types its code uses — so it is the one
/// that says whether a rule was kept.
/// </remarks>
[TestClass]
public class LayeringTests
{
    private const string Domain = "Lembos.Orchestrator.Domain";
    private const string Application = "Lembos.Orchestrator.Application";
    private const string Infrastructure = "Lembos.Orchestrator.Infrastructure";
    private const string GraphQL = "Lembos.Orchestrator.GraphQL";
    private const string Api = "Lembos.Orchestrator.Api";

    // Frameworks, by prefix. A layer that has no business with one must not compile against any of its parts.
    private const string EntityFramework = "Microsoft.EntityFrameworkCore";
    private const string Temporal = "Temporalio";
    private const string HotChocolate = "HotChocolate";
    private const string AspNetCore = "Microsoft.AspNetCore";

    public static IEnumerable<object[]> Rules =>
    [
        // The model knows nothing outside itself.
        [Domain, new[] { Application, Infrastructure, GraphQL, Api, EntityFramework, Temporal, HotChocolate, AspNetCore }],

        // Use cases, persistence-ignorant and transport-ignorant. The trigger contract it owes workflows
        // through is the dependency-free abstractions package, not the one that brings EF and Temporal.
        [Application, new[] { Infrastructure, GraphQL, Api, EntityFramework, Temporal, HotChocolate, AspNetCore }],

        // Persistence serves the Application layer and knows nothing of how it is reached.
        [Infrastructure, new[] { GraphQL, Api, HotChocolate }],

        // The schema speaks the Application's contracts. A domain type here would make the published schema
        // a function of the model's internals, and a domain exception would be a second error vocabulary.
        [GraphQL, new[] { Domain, Infrastructure, Api, EntityFramework }],

        // The host composes; it does not model. Seeding, which writes domain data, is Infrastructure's.
        [Api, new[] { Domain }]
    ];

    // Why: each rule names a dependency that was, or could quietly become, real — and none of them fails to
    // compile when broken.
    [TestMethod]
    [DynamicData(nameof(Rules))]
    public void ALayer_CompilesOnlyAgainstWhatItMay(string layer, string[] forbidden)
    {
        var references = Assembly.Load(layer).GetReferencedAssemblies()
            .Select(reference => reference.Name!)
            .ToList();

        // An assembly that references nothing of the platform would pass every rule while proving nothing.
        Assert.IsTrue(
            layer == Domain || references.Any(name => name.StartsWith("Lembos.", StringComparison.Ordinal)),
            $"{layer} references no Lembos assembly — the reflection is looking at the wrong thing.");

        var broken = references
            .Where(name => forbidden.Any(prefix =>
                name == prefix || name.StartsWith(prefix + ".", StringComparison.Ordinal)))
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.IsEmpty(broken, $"{layer} compiles against {string.Join(", ", broken)}.");
    }
}
