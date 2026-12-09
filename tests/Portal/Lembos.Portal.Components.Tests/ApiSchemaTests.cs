using Lembos.Portal.Components.Reference;

namespace Lembos.Portal.Components.Tests;

/// <summary>The API reference's reading of the published contract.</summary>
[TestClass]
public class ApiSchemaTests
{
    // Why: the page reads the contract embedded at build time. A broken embed, or a parser that skips a kind of
    // definition, would show an empty or partial reference that looks complete.
    [TestMethod]
    public void TheEmbeddedContract_StartsWithTheRoots_AndKeepsTheirPermissionsAndDescriptions()
    {
        // Given
        var schema = ApiSchema.Current;

        // When
        var apis = schema.Find("Query")?.Fields.SingleOrDefault(field => field.Name == "apis");

        // Then
        Assert.AreEqual("Query", schema.Types[0].Name);
        Assert.IsNotNull(schema.Find("Mutation"));
        Assert.IsNotNull(apis);
        Assert.AreEqual("catalog:apis:read", apis.Permission);
        Assert.AreEqual("ApiConnection", apis.TypeName);
        Assert.IsFalse(string.IsNullOrWhiteSpace(schema.Find("ReadinessSection")?.Description));
        Assert.IsTrue(schema.Types.Any(type => type.Kind == ApiTypeKind.Enum && type.Values.Count > 0));
    }

    // Why: a deprecated field is still in the contract until the next major version, and a client reading the
    // reference must see that it is going and why.
    [TestMethod]
    public void ADeprecatedFieldAndArgument_CarryTheirReason()
    {
        // Given
        const string sdl = """
            type Query {
              "Old."
              old(size: Int @deprecated(reason: "Use first.")): String @deprecated(reason: "Use new.")
              new: String
            }
            """;

        // When
        var old = ApiSchema.Parse(sdl).Find("Query")!.Fields.Single(field => field.Name == "old");

        // Then
        Assert.AreEqual("Use new.", old.Deprecation);
        Assert.AreEqual("Use first.", old.Arguments.Single().Deprecation);
        Assert.AreEqual("String", old.Type);
    }

    // Why: a reader searching for what they want to do knows a field's name or a word from its description,
    // rather than the name of the type that holds it.
    [TestMethod]
    public void Search_FindsATypeByItsFieldsAndDescriptions_InAnyCase()
    {
        // Given
        const string sdl = """
            "A built image."
            type Artifact { digest: String }
            type Group { "Who belongs to it." members: [String] }
            """;
        var schema = ApiSchema.Parse(sdl);

        // When
        var byField = schema.Search("DIGEST");
        var byDescription = schema.Search("belongs");

        // Then
        Assert.AreEqual("Artifact", byField.Single().Name);
        Assert.AreEqual("Group", byDescription.Single().Name);
        Assert.HasCount(2, schema.Search(" "));
    }

    // Why: the tags are on root fields only, so a type's module is worked out. Placed by any module that reaches it,
    // nearly every type would be shared, and the grouping would show one long list under another name.
    [TestMethod]
    public void EachTypeIsInTheModuleNearestIt_AndWhatSeveralReachAlikeIsShared()
    {
        // Given
        var schema = ApiSchema.Current;

        // Then
        Assert.AreEqual("catalog", schema.Find("Api")?.Module);
        Assert.AreEqual("organization", schema.Find("Group")?.Module);
        Assert.AreEqual("delivery", schema.Find("Environment")?.Module);
        Assert.IsNull(schema.Find("PageInfo")?.Module);
        Assert.AreEqual("catalog", schema.Find("Query")!.Fields.Single(field => field.Name == "apis").Module);

        var counts = schema.Types.Where(type => type.Kind != ApiTypeKind.Operations)
            .GroupBy(type => ApiSchema.ModuleTitle(type.Module))
            .ToDictionary(group => group.Key, group => group.Count());
        TestContext.WriteLine(string.Join(", ", counts.Select(pair => $"{pair.Key} {pair.Value}")));
        Assert.IsLessThan(schema.Types.Count / 4, counts[ApiSchema.SharedTitle]);
    }

    public TestContext TestContext { get; set; } = null!;
}
