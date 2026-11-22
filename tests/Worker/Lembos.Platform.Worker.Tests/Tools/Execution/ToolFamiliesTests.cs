using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Tools.Execution;
using Lembos.Platform.Worker.Tools.Execution.Configuration;

namespace Lembos.Platform.Worker.Tests.Tools.Execution;

/// <summary>
/// Every tool a level can be applied with has a variant in every family this fleet keeps per tool: a work context, the
/// preparer that makes it and the executor that carries it out (ADR012). A tool added to the platform is then a
/// checklist the build enforces, rather than work that reaches a fleet with nothing to do it.
/// </summary>
[TestClass]
public class ToolFamiliesTests
{
    private static readonly Assembly Worker = typeof(ToolWorkContext).Assembly;

    /// <summary>The context records the payload converter is told about, by the tool each is for.</summary>
    private static IReadOnlyDictionary<BlueprintToolType, Type> Contexts { get; } =
        typeof(ToolWorkContext).GetCustomAttributes<JsonDerivedTypeAttribute>()
            .Select(derived => derived.DerivedType)
            .ToDictionary(type => ((ToolWorkContext)RuntimeHelpers.GetUninitializedObject(type)).ToolType);

    // Why: a context record the converter is not told about crosses the workflow as its base, and the work fails there,
    // after its group started — and a tool with no context record has no way to reach its fleet at all.
    [TestMethod]
    public void EveryTool_HasAWorkContext_TheConverterKnows()
    {
        var concrete = Worker.GetTypes()
            .Where(type => type is { IsAbstract: false } && type.IsSubclassOf(typeof(ToolWorkContext)));

        Assert.AreSequenceEqual(Enum.GetValues<BlueprintToolType>(), Contexts.Keys.Order().ToList());
        Assert.AreSequenceEqual(Names(concrete), Names(Contexts.Values));
    }

    // Why: a tool without a preparer is refused at preparation as "nothing in this fleet runs it"; two would make what
    // the tool works from depend on registration order.
    [TestMethod]
    public void EveryTool_HasOnePreparer()
    {
        var preparers = Worker.GetTypes()
            .Where(type => type is { IsAbstract: false } && typeof(IToolPreparer).IsAssignableFrom(type))
            .Select(type => (IToolPreparer)Activator.CreateInstance(type, new ToolchainConfig())!);

        Assert.AreSequenceEqual(Enum.GetValues<BlueprintToolType>(), preparers.Select(preparer => preparer.ToolType).Order().ToList());
    }

    // Why: a context no executor takes would be prepared, and then sent to a queue with nothing to carry it out. An
    // executor may take a base the contexts of several tools share — the module fleet's runs Terraform's and OpenTofu's.
    [TestMethod]
    public void EveryWorkContext_HasAnExecutor()
    {
        var taken = Worker.GetTypes()
            .Where(type => type is { IsAbstract: false } && type.Name.EndsWith("Executor", StringComparison.Ordinal))
            .SelectMany(type =>
                type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Select(method => method.GetParameters().FirstOrDefault()?.ParameterType)
            .OfType<Type>()
            .Where(parameter => parameter.IsSubclassOf(typeof(ToolWorkContext)))
            .Distinct()
            .ToList();

        var executed = Contexts.Values.Where(context => taken.Any(parameter => parameter.IsAssignableFrom(context)));

        Assert.AreSequenceEqual(Names(Contexts.Values), Names(executed));
    }

    private static List<string> Names(IEnumerable<Type> types) => [.. types.Select(type => type.FullName!).Order(StringComparer.Ordinal)];
}
