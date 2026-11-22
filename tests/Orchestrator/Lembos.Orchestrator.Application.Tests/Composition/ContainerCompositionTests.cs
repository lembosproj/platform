using DispatchR;
using DispatchR.Abstractions.Send;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Microsoft.Extensions.DependencyInjection;

namespace Lembos.Orchestrator.Application.Tests.Composition;

/// <summary>
/// Whether the Orchestrator can be assembled at all.
/// <para>
/// Every other test in this project constructs a handler directly, which is the right shape for asserting
/// what a handler <em>does</em> and says nothing about whether a container could ever have built it. With
/// 305 requests, 305 handlers, 113 validators, and four behaviors, "it compiles" is a long way from "it
/// runs" — a handler whose constructor asks for something nobody registered is a clean build and a broken
/// deployment.
/// </para>
/// </summary>
[TestClass]
public class ContainerCompositionTests
{
    // Why: this is the whole-graph check. ValidateOnBuild walks every descriptor — including the closed
    // generic handler and behavior registrations DispatchR adds per request — and refuses to hand back a
    // provider that cannot construct one of them. ValidateScopes additionally catches a singleton capturing
    // the DbContext, which would silently serve one request's state to the next.
    [TestMethod]
    public void TheContainerCanConstructEveryRegistration()
    {
        using var services = new OrchestratorServices();

        // Building it is the assertion; reaching the mediator proves the entry point itself resolves.
        using var scope = services.CreateScope();
        Assert.IsNotNull(scope.ServiceProvider.GetRequiredService<IMediator>());
    }

    // Why: a request with no handler is only discoverable at dispatch, and then only for the one request
    // somebody happened to send. Asserted statically so the whole surface is covered at once.
    [TestMethod]
    public void EveryRequestHasExactlyOneHandler()
    {
        var handlers = HandlerImplementations();
        var requests = RequestTypes().ToList();

        // A reflection test that found nothing would pass while proving nothing. The floor is deliberately
        // well below the current count so it never needs editing, but far above zero.
        Assert.IsGreaterThan(200, requests.Count, "Request discovery found almost nothing — the reflection is wrong.");
        Assert.IsGreaterThan(200, handlers.Count, "Handler discovery found almost nothing — the reflection is wrong.");

        var problems = new List<string>();

        foreach (var (request, response) in requests)
        {
            var expected = typeof(IRequestHandler<,>).MakeGenericType(request, response);
            var matching = handlers.Where(expected.IsAssignableFrom).ToList();

            if (matching.Count == 0)
                problems.Add($"{request.Name} has no handler.");
            else if (matching.Count > 1)
                problems.Add(
                    $"{request.Name} has {matching.Count} handlers: "
                    + string.Join(", ", matching.Select(handler => handler.Name)));
        }

        Assert.IsEmpty(problems, string.Join(Environment.NewLine, problems));
    }

    // Why: a handler for a request that no longer exists is dead code the compiler cannot see, because it is
    // only ever reached through the mediator.
    [TestMethod]
    public void EveryHandlerServesARequestThatStillExists()
    {
        var requests = RequestTypes().Select(entry => entry.Request).ToHashSet();

        var orphans = HandlerImplementations()
            .SelectMany(handler => handler.GetInterfaces()
                .Where(contract => contract.IsGenericType
                    && contract.GetGenericTypeDefinition() == typeof(IRequestHandler<,>))
                .Select(contract => (Handler: handler, Request: contract.GetGenericArguments()[0])))
            .Where(entry => !requests.Contains(entry.Request))
            .Select(entry => $"{entry.Handler.Name} handles {entry.Request.Name}, which is not a contract.")
            .ToList();

        Assert.IsEmpty(orphans, string.Join(Environment.NewLine, orphans));
    }

    // Why: the composed container is the definition of what a host must provide, and that list is only
    // useful if it is exhaustive. If a new abstraction appears without a registration, this fails naming it
    // — instead of the API failing on whichever request reaches it first in whichever environment.
    [TestMethod]
    public void EveryApplicationAbstractionIsAccountedFor()
    {
        var applicationAbstractions = DependencyInjection.ApplicationAssembly
            .GetExportedTypes()
            .Where(type => type.IsInterface && type.Namespace?.EndsWith(".Abstractions") == true)
            .Where(type => !type.IsGenericTypeDefinition)
            .ToList();

        Assert.AreSequenceEqual(
            [
                typeof(ICurrentPrincipal),
                typeof(ICurrentPrincipalReach),
                typeof(IOwnershipGuard),
                typeof(IPrincipalReachStore),
                typeof(IRefusalNames),
                typeof(IEntityActivitySource),
                typeof(IExpectedConcurrencyToken),
                typeof(IAuditActor),
                typeof(IUnitOfWorkAccessor)
            ], applicationAbstractions, SequenceOrder.InAnyOrder, "The set of Application abstractions changed. Anything new either needs a registration in "
            + "AddOrchestratorApplication/AddOrchestratorInfrastructure, or has to be supplied by the host "
            + "and documented in ADR008.");

        using var services = new OrchestratorServices();
        using var scope = services.CreateScope();

        // Of those six, five are registered by the layers themselves; only ICurrentPrincipal comes from the
        // fixture standing in for a host, because only a transport can read a validated token.
        Assert.IsNotNull(scope.ServiceProvider.GetService<IOwnershipGuard>());
        Assert.IsNotNull(scope.ServiceProvider.GetService<IUnitOfWorkAccessor>());
        Assert.IsNotNull(scope.ServiceProvider.GetService<ICurrentPrincipal>());

        // Reach is resolved from the Orchestrator's own tables rather than from a token claim, so unlike the
        // principal itself it is something the layers supply and a host cannot substitute.
        Assert.IsNotNull(scope.ServiceProvider.GetService<ICurrentPrincipalReach>());
        Assert.IsNotNull(scope.ServiceProvider.GetService<IPrincipalReachStore>());
        Assert.IsNotNull(scope.ServiceProvider.GetService<IRefusalNames>());

        // What the unit-of-work behaviour announces from once a commit has landed. The DbContext under
        // another name — it is the thing that knows what moved, and the behaviour is the first moment at
        // which saying so is true.
        Assert.IsNotNull(scope.ServiceProvider.GetService<IEntityActivitySource>());

        // What compares an edit's expected version, at the load (ADR008). The DbContext again, because it is what
        // loads the aggregate.
        Assert.IsNotNull(scope.ServiceProvider.GetService<IExpectedConcurrencyToken>());

        // Whom a commit's audit entries name (ADR003). The DbContext once more, because it writes them.
        Assert.IsNotNull(scope.ServiceProvider.GetService<IAuditActor>());
    }

    /// <summary>
    /// Every request, the internal ones too: a command only a local trigger handler sends is still dispatched through the
    /// pipeline.
    /// </summary>
    internal static IEnumerable<(Type Request, Type Response)> RequestTypes()
    {
        foreach (var type in DependencyInjection.ApplicationAssembly.GetTypes()
                     .Where(candidate => candidate is { IsClass: true, IsAbstract: false }))
        {
            var marker = type.GetInterfaces().FirstOrDefault(contract =>
                contract.IsGenericType && contract.GetGenericTypeDefinition() == typeof(IRequest<,>));

            if (marker is not null)
                yield return (type, marker.GetGenericArguments()[1]);
        }
    }

    private static List<Type> HandlerImplementations() =>
        [.. DependencyInjection.ApplicationAssembly.GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false })
            // Behaviors implement IRequestHandler too — they are the links in the pipeline chain — so they
            // are excluded by the interface that makes them a behavior rather than a destination.
            .Where(type => !type.GetInterfaces().Any(contract =>
                contract.IsGenericType
                && contract.GetGenericTypeDefinition() == typeof(IPipelineBehavior<,>)))
            .Where(type => type.GetInterfaces().Any(contract =>
                contract.IsGenericType
                && contract.GetGenericTypeDefinition() == typeof(IRequestHandler<,>)))];
}
