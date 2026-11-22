using DispatchR;
using Lembos.Core.Authorization;
using Lembos.Core.Organization;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Infrastructure;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lembos.Orchestrator.Application.Tests.Fixtures;

/// <summary>
/// The Orchestrator composed the way a host composes it: both layers registered through their own
/// <c>Add*</c> extensions, over a real container, with a real <see cref="OrchestratorDbContext"/>.
/// <para>
/// This fixture is the <b>executable definition of what a host must supply</b>. Everything the Application
/// layer needs comes from the two extension methods; the only thing left over is
/// <see cref="ICurrentPrincipal"/>, which has no implementation in <c>src</c> because it is read from a
/// validated token. If a future abstraction is added without a registration, composing this fixture fails
/// naming it, rather than the API failing on whichever request happens to reach it first.
/// </para>
/// <para>
/// Everything else in this test project constructs handlers directly, which deliberately bypasses the
/// pipeline. This is the one place the pipeline actually runs.
/// </para>
/// </summary>
internal sealed class OrchestratorServices : IDisposable
{
    private readonly OrchestratorDatabase _database;
    private readonly ServiceProvider _provider;

    /// <summary>
    /// The principal the next dispatch will see. Settable because permissions are a property of the caller
    /// rather than of the composition, so one fixture can exercise an authorized request and an unauthorized
    /// one without rebuilding the container.
    /// </summary>
    /// <remarks>
    /// Reach is deliberately not settable here. It is resolved from the database by the layer under test, so a
    /// test that needs it arranges a real group membership — see <see cref="TestData.SeedPrincipals"/>.
    /// </remarks>
    internal MutablePrincipal Principal { get; } = new();

    /// <summary>
    /// A context outside the request scope, for arranging state before dispatch and asserting after it.
    /// Deliberately a different instance from the one a handler resolves, so an assertion cannot pass by
    /// reading the change tracker the handler wrote to.
    /// </summary>
    internal OrchestratorDbContext Context => _database.Context;

    /// <summary>The underlying database, so the existing seeding fixtures can be reused unchanged.</summary>
    internal OrchestratorDatabase Database => _database;

    /// <param name="mode">
    /// Which mode the platform is composed in. Registered <b>before</b> the Application layer, which uses
    /// <c>TryAddSingleton</c> for its default — so this is the same override a host performs, exercised the
    /// same way rather than through a test-only seam.
    /// </param>
    /// <param name="directoryOwnsRoles">
    /// Whether the platform contract binds any directory group to a role. Separate from the mode because the
    /// two are independent in practice: taking people from a directory while deciding for yourself what each
    /// of them may do is the default arrangement, and the one this flag distinguishes.
    /// </param>
    internal OrchestratorServices(
        UserManagementMode mode = UserManagementMode.SelfManaged,
        bool directoryOwnsRoles = false)
    {
        _database = new OrchestratorDatabase();

        var services = new ServiceCollection();

        // The host owns the provider and the connection string, which is exactly why the Infrastructure
        // extension does not register the context itself — and why this can point at SQLite.
        services.AddDbContext<OrchestratorDbContext>(options => options.UseSqlite(_database.Connection));

        services.AddSingleton(new UserManagementConfig { Mode = mode, DirectoryOwnsRoles = directoryOwnsRoles });

        services.AddOrchestratorApplication();
        services.AddOrchestratorInfrastructure();

        // ── What a host must supply, and nothing more ──
        // Two things, both of which the Application layer takes as dependencies without registering:
        //
        //   ICurrentPrincipal        — read from a validated token, so only a transport can produce it.
        //   ILogger<T>               — PolicyEvaluator logs its decisions; a host configures real logging.
        //   IDataProtectionProvider  — execution-target credentials are encrypted with it, and where the
        //                              key ring lives is a deployment decision. Ephemeral here, because
        //                              these tests never need material to survive the process.
        //
        // Registered here rather than inside AddOrchestratorApplication on purpose. An extension method that
        // quietly called AddLogging() would override a host that had configured logging deliberately, and it
        // would hide the dependency instead of declaring it.
        services.AddScoped<ICurrentPrincipal>(_ => Principal.Snapshot());
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddDataProtection();

        // validateScopes catches a singleton capturing a scoped dependency — the classic way a DbContext
        // outlives its request and starts serving stale state. validateOnBuild surfaces an unconstructable
        // registration here rather than on first use.
        _provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });
    }

    internal IServiceScope CreateScope() => _provider.CreateScope();

    /// <summary>
    /// Dispatches through the mediator, in its own scope, exactly as a transport would — so validation,
    /// permission, policy, and the unit of work all run.
    /// </summary>
    internal async Task<TResponse> SendAsync<TRequest, TResponse>(
        TRequest request,
        CancellationToken cancellationToken = default)
        where TRequest : class, DispatchR.Abstractions.Send.IRequest<TRequest, ValueTask<TResponse>>
    {
        using var scope = CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

        return await mediator.Send(request, cancellationToken);
    }

    /// <summary>Resolves a service in its own scope — for asserting that the container can build it at all.</summary>
    internal object? Resolve(Type serviceType)
    {
        using var scope = CreateScope();
        return scope.ServiceProvider.GetService(serviceType);
    }

    public void Dispose()
    {
        _provider.Dispose();
        _database.Dispose();
    }
}

/// <summary>
/// A principal a test can reassign between dispatches. <see cref="Snapshot"/> hands the pipeline an
/// immutable copy, so a request cannot observe the identity changing underneath it.
/// </summary>
internal sealed class MutablePrincipal
{
    internal Guid? PrincipalId { get; set; }

    internal List<Permission> Permissions { get; } = [];

    internal Guid? ActorId { get; set; }

    internal MutablePrincipal As(Guid principalId)
    {
        PrincipalId = principalId;
        return this;
    }

    internal MutablePrincipal WithPermissions(params Permission[] permissions)
    {
        Permissions.Clear();
        Permissions.AddRange(permissions);
        return this;
    }

    internal ICurrentPrincipal Snapshot() =>
        new SnapshotPrincipal(PrincipalId, [.. Permissions], ActorId);

    private sealed record SnapshotPrincipal(
        Guid? PrincipalId,
        IReadOnlyCollection<Permission> Permissions,
        Guid? ActorId) : ICurrentPrincipal;
}
