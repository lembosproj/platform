using System.Text.RegularExpressions;
using Lembos.Orchestrator.Domain.SeedWork;
using Path = System.IO.Path;

namespace Lembos.Orchestrator.Api.Tests;

/// <summary>
/// Every value with one shape per type reaches the published schema as an interface with an object type per variant,
/// read through fragments (ADR009) — found from the domain rather than listed.
/// </summary>
[TestClass]
public class PolymorphicSchemaTests
{
    // Why: a variant with no object type is served as its interface alone, so a fragment can never select its fields
    // and the Portal renders it as nothing — with no error anywhere to say so.
    [TestMethod]
    public void EveryUnion_IsAnInterface_WithAnObjectTypePerVariant()
    {
        var schema = File.ReadAllText(Path.Combine(
            RepositoryRoot(), "src", "Orchestrator", "Lembos.Orchestrator.GraphQL.Client", "Public", "schema.graphql"));
        var domain = typeof(PolymorphicValueObject<>).Assembly;
        var missing = new List<string>();

        var roots = domain.GetTypes()
            .Where(type => type is { IsAbstract: true, BaseType: { IsGenericType: true } baseType }
                           && baseType.GetGenericTypeDefinition() == typeof(PolymorphicValueObject<>));

        foreach (var root in roots)
        {
            if (!Regex.IsMatch(schema, $@"^interface {root.Name} \{{", RegexOptions.Multiline))
                missing.Add($"interface {root.Name}");

            foreach (var variant in domain.GetTypes().Where(type => !type.IsAbstract && root.IsAssignableFrom(type)))
            {
                if (!Regex.IsMatch(schema, $@"^type {variant.Name} implements [^{{]*\b{root.Name}\b", RegexOptions.Multiline))
                    missing.Add($"type {variant.Name} implements {root.Name}");
            }
        }

        Assert.IsEmpty(missing, $"Not in the published schema: {string.Join("; ", missing)}");
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "contracts")))
            directory = directory.Parent;

        return directory?.FullName ?? throw new DirectoryNotFoundException("The repository root was not found.");
    }
}
