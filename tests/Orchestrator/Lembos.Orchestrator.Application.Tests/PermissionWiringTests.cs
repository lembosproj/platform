using System.Reflection;
using DispatchR.Abstractions.Send;
using Lembos.Orchestrator.Application.Authorization;
using Lembos.Orchestrator.Application.Common;

namespace Lembos.Orchestrator.Application.Tests;

/// <summary>
/// Guards the two authorization mistakes that are invisible at runtime: a command reachable by any
/// authenticated caller because it declares no permission, and a permission string that parses to nothing
/// and therefore gates nothing while looking configured.
/// <para>
/// This is a test rather than only a startup check so the failure arrives in CI, on the commit that
/// introduced it, naming the request — instead of on first boot of a deployment.
/// </para>
/// </summary>
[TestClass]
public class PermissionWiringTests
{
    private static Assembly Contracts => DependencyInjection.ApplicationAssembly;

    // Why: the two forms of the closed set must stay in bijection. Each value is written once — the instances
    // are built from the constants — so they cannot disagree on a *value*, but a constant with no instance, or
    // an instance missing from GetAll(), would leave a permission that a route can require and no role can
    // ever hold.
    [TestMethod]
    public void EveryPermissionConstantHasAnInstanceAndViceVersa()
    {
        var constants = ConstantValues.ToList();

        var instances = Core.Authorization.Permission.GetAll()
            .Select(permission => permission.ToString())
            .ToList();

        Assert.IsGreaterThan(40, constants.Count, "Constant discovery found almost nothing.");
        Assert.AreSequenceEqual(constants, instances, SequenceOrder.InAnyOrder);
    }

    // Why: the attribute still takes a string, so the constants make the right thing easy rather than the
    // wrong thing impossible. This is what keeps a hand-typed literal from slipping through — and it is why
    // the "unknown permission" checks below stay even though the compiler now catches a misspelled *constant*.
    [TestMethod]
    public void NoContractSpellsItsPermissionAsALiteral()
    {
        var literals = Contracts.GetTypes()
            .Select(type => (Type: type, Attribute: type.GetCustomAttribute<RequiresPermissionAttribute>(inherit: false)))
            .Where(entry => entry.Attribute is not null)
            .Where(entry => !ConstantValues.Contains(entry.Attribute!.Permission))
            .Select(entry => $"{entry.Type.Name} requires '{entry.Attribute!.Permission}'")
            .ToList();

        // Every declared value is a known constant. A literal that happened to be correct is indistinguishable
        // from a constant at runtime, so this is a value check rather than a syntax one — the compiler covers
        // the rest by refusing an unknown constant name.
        Assert.IsEmpty(literals, string.Join(Environment.NewLine, literals));
    }

    /// <remarks>
    /// The public names and every use class of the internal ones — the scope itself is a prefix, not a permission.
    /// </remarks>
    private static readonly HashSet<string> ConstantValues =
    [
        .. new[] { typeof(Lembos.Core.Authorization.PermissionNames) }
            .Concat(typeof(Lembos.Core.Authorization.InternalPermissionNames).GetNestedTypes(BindingFlags.Public))
            .SelectMany(type => type.GetFields(BindingFlags.Public | BindingFlags.Static))
            .Where(field => field.IsLiteral && field.FieldType == typeof(string))
            .Select(field => (string)field.GetRawConstantValue()!)
    ];

    [TestMethod]
    public void EveryCommandDeclaresAKnownPermission()
    {
        var problems = PermissionRegistry.Validate(Contracts);

        Assert.IsEmpty(
            problems,
            "Commands with missing or unknown permissions:" + Environment.NewLine + string.Join(Environment.NewLine, problems));
    }

    // Why: reads are gated too. A query with no permission would let any authenticated caller enumerate
    // the catalog, which is the layer's whole purpose.
    [TestMethod]
    public void EveryQueryDeclaresAKnownPermission()
    {
        var problems = new List<string>();

        foreach (var queryType in Contracts.GetTypes()
                     .Where(type => type is { IsClass: true, IsAbstract: false } && typeof(IQuery).IsAssignableFrom(type)))
        {
            var attribute = queryType.GetCustomAttribute<RequiresPermissionAttribute>(inherit: false);
            if (attribute is null)
                problems.Add($"{queryType.Name} declares no [RequiresPermission].");
            else if (!Core.Authorization.Permission.IsValid(attribute.Permission))
                problems.Add($"{queryType.Name} requires unknown permission '{attribute.Permission}'.");
        }

        Assert.IsEmpty(problems, string.Join(Environment.NewLine, problems));
    }

    // Why: a request that is neither marked ICommand nor IQuery skips the unit-of-work decision entirely —
    // it would either fail to commit or commit on a read path, and both are silent.
    [TestMethod]
    public void EveryRequestIsMarkedAsEitherCommandOrQuery()
    {
        var unmarked = Contracts.GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false })
            .Where(type => type.GetInterfaces().Any(contract =>
                contract.IsGenericType && contract.GetGenericTypeDefinition() == typeof(IRequest<,>)))
            .Where(type => !typeof(ICommand).IsAssignableFrom(type) && !typeof(IQuery).IsAssignableFrom(type))
            .Select(type => type.Name)
            .ToList();

        Assert.IsEmpty(unmarked, "Unmarked requests: " + string.Join(", ", unmarked));
    }

    // Why: a command and a query answering to the same request type would make the pipeline's commit
    // decision ambiguous.
    [TestMethod]
    public void NoRequestIsBothCommandAndQuery()
    {
        var both = Contracts.GetTypes()
            .Where(type => typeof(ICommand).IsAssignableFrom(type) && typeof(IQuery).IsAssignableFrom(type))
            .Select(type => type.Name)
            .ToList();

        Assert.IsEmpty(both, string.Join(", ", both));
    }

    [TestMethod]
    public void EveryRequestHasExactlyOneHandler()
    {
        var handlers = DependencyInjection.ApplicationAssembly.GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false })
            .SelectMany(type => type.GetInterfaces()
                .Where(contract => contract.IsGenericType
                    && contract.GetGenericTypeDefinition() == typeof(IRequestHandler<,>))
                .Select(contract => contract.GetGenericArguments()[0]))
            .ToList();

        var requests = Contracts.GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false })
            .Where(type => typeof(ICommand).IsAssignableFrom(type) || typeof(IQuery).IsAssignableFrom(type))
            .ToList();

        var unhandled = requests.Where(request => !handlers.Contains(request)).Select(type => type.Name).ToList();
        var duplicated = handlers.GroupBy(request => request)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key.Name)
            .ToList();

        Assert.IsEmpty(unhandled, "Requests with no handler: " + string.Join(", ", unhandled));
        Assert.IsEmpty(duplicated, "Requests with several handlers: " + string.Join(", ", duplicated));
    }
}
