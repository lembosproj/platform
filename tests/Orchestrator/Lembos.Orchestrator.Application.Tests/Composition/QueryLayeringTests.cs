using System.Reflection;
using DispatchR.Abstractions.Send;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.SeedWork;
using Microsoft.Extensions.DependencyInjection;

namespace Lembos.Orchestrator.Application.Tests.Composition;

/// <summary>
/// That a query cannot change anything, by construction rather than by care (ADR008).
/// </summary>
/// <remarks>
/// A query reads through a read store, or — when it has to ask the aggregate itself, as placement, walks and
/// impact analysis do — through the aggregate's reader, which has no <c>Add</c> or <c>Update</c>. Handing a
/// query a repository compiles, works, and quietly makes the read side able to write; nothing at runtime
/// would say so, because queries never reach the unit of work. About a dozen had drifted that way.
/// </remarks>
[TestClass]
public class QueryLayeringTests
{
    private static Assembly Application => DependencyInjection.ApplicationAssembly;

    private static Assembly Domain => typeof(IRepository<>).Assembly;

    // Why: the rule itself. Followed through every Application service a handler is given, and through the
    // implementations of the interfaces it is given, because a repository one constructor away writes just as
    // well as one in the handler's own.
    [TestMethod]
    public void AQueryHandler_NeverReachesARepository()
    {
        var handlers = Application.GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false })
            .Where(type => type.GetInterfaces().Any(contract =>
                contract.IsGenericType
                && contract.GetGenericTypeDefinition() == typeof(IRequestHandler<,>)
                && typeof(IQuery).IsAssignableFrom(contract.GetGenericArguments()[0])))
            .ToList();

        Assert.IsGreaterThan(50, handlers.Count, "Query handler discovery found almost nothing — the reflection is wrong.");

        var problems = handlers
            .SelectMany(handler => WritersReachableFrom(handler).Select(path => $"{handler.Name}: {path}"))
            .ToList();

        Assert.IsEmpty(problems, string.Join(Environment.NewLine, problems));
    }

    // Why: a reader resolved to a second instance would load the aggregate twice in one request — and a command
    // that read through one and wrote through the other would save a copy it never changed.
    [TestMethod]
    public void EveryReaderResolvesToItsRepository()
    {
        var readers = Domain.GetTypes()
            .Where(type => type.IsInterface && type.Name.EndsWith("Reader", StringComparison.Ordinal))
            .ToList();

        Assert.IsGreaterThan(10, readers.Count, "Reader discovery found almost nothing — the reflection is wrong.");

        using var services = new OrchestratorServices();
        using var scope = services.CreateScope();

        var problems = new List<string>();

        foreach (var reader in readers)
        {
            var repository = Domain.GetTypes().SingleOrDefault(type =>
                type.IsInterface && type != reader && reader.IsAssignableFrom(type) && IsRepository(type));

            if (repository is null)
            {
                problems.Add($"{reader.Name} is extended by no repository.");
                continue;
            }

            if (!ReferenceEquals(
                    scope.ServiceProvider.GetRequiredService(reader),
                    scope.ServiceProvider.GetRequiredService(repository)))
            {
                problems.Add($"{reader.Name} resolves to a different instance than {repository.Name}.");
            }
        }

        Assert.IsEmpty(problems, string.Join(Environment.NewLine, problems));
    }

    private static bool IsRepository(Type type) =>
        type.GetInterfaces().Append(type).Any(contract =>
            contract.IsGenericType && contract.GetGenericTypeDefinition() == typeof(IRepository<>));

    private static bool CanWrite(Type type) =>
        IsRepository(type) || type == typeof(IUnitOfWork) || type == typeof(IUnitOfWorkAccessor);

    /// <summary>Each path from <paramref name="root"/> to something that can write, as "A → B → IRepository".</summary>
    private static IEnumerable<string> WritersReachableFrom(Type root)
    {
        var visited = new HashSet<Type> { root };
        var pending = new Queue<(Type Type, string Path)>([(root, root.Name)]);

        while (pending.TryDequeue(out var current))
        {
            foreach (var dependency in ConstructorDependencies(current.Type))
            {
                var path = $"{current.Path} → {dependency.Name}";

                if (CanWrite(dependency))
                {
                    yield return path;
                    continue;
                }

                foreach (var next in ApplicationTypesBehind(dependency))
                {
                    if (visited.Add(next))
                        pending.Enqueue((next, next == dependency ? path : $"{path} ({next.Name})"));
                }
            }
        }
    }

    private static IEnumerable<Type> ConstructorDependencies(Type type) =>
        type.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .SelectMany(constructor => constructor.GetParameters())
            .Select(parameter => parameter.ParameterType)
            .Distinct();

    /// <summary>
    /// The Application types a dependency stands for: itself if it is an Application class, its Application
    /// implementations if it is an interface. Anything outside Application is a leaf — a read store, a reader,
    /// a framework service.
    /// </summary>
    private static IEnumerable<Type> ApplicationTypesBehind(Type dependency)
    {
        if (dependency.Assembly == Application && dependency is { IsClass: true, IsAbstract: false })
            return [dependency];

        if (dependency.IsInterface)
        {
            return Application.GetTypes().Where(type =>
                type is { IsClass: true, IsAbstract: false } && dependency.IsAssignableFrom(type));
        }

        return [];
    }
}
