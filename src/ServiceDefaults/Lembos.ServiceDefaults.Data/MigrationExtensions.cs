using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Lembos.ServiceDefaults.Data;

/// <summary>Seeds data a service cannot function without — built-in roles, seeded guardrails.</summary>
public interface IDbSeeder<in TContext> where TContext : DbContext
{
    Task SeedAsync(TContext context, IServiceProvider services, CancellationToken cancellationToken);
}

/// <summary>Applies migrations before the service accepts its first request.</summary>
/// <remarks>
/// <para>
/// At startup rather than at deployment, because Aspire brings the database up alongside the service, and a
/// separate migration step would need its own orchestration to run in between. The cost: two replicas that start
/// together both try to migrate. Postgres serialises them through the migration history table's lock, and the
/// second one finds nothing to apply.
/// </para>
/// <para>
/// <b>Before</b> matters, and it is why this runs in the <em>starting</em> phase rather than as an ordinary hosted
/// service. Kestrel is a hosted service too, and <c>WebApplicationBuilder</c> registers it before any application
/// code runs. So a migration registered here as an ordinary hosted service starts <em>after</em> the port is bound.
/// The window is small and the failures are not. The Identity Server reads its Data Protection key ring from a table
/// these migrations create, so a request inside that window fails on a missing <c>DataProtectionKeys</c> table. And
/// queries can run against an <c>__EFMigrationsHistory</c> table that does not exist yet.
/// </para>
/// </remarks>
public static class MigrationExtensions
{
    private const string ActivitySourceName = "Lembos.Migrations";
    private const string SkipVariable = "LEMBOS_SKIP_MIGRATIONS";

    internal static readonly ActivitySource Source = new(ActivitySourceName);

    extension(IServiceCollection services)
    {
        public IServiceCollection AddMigration<TContext>() where TContext : DbContext =>
            services.AddMigration<TContext>((_, _, _) => Task.CompletedTask);

        public IServiceCollection AddMigration<TContext, TSeeder>()
            where TContext : DbContext
            where TSeeder : class, IDbSeeder<TContext>
        {
            services.AddScoped<IDbSeeder<TContext>, TSeeder>();

            return services.AddMigration<TContext>((context, provider, token) =>
                provider.GetRequiredService<IDbSeeder<TContext>>().SeedAsync(context, provider, token));
        }

        private IServiceCollection AddMigration<TContext>(
            Func<TContext, IServiceProvider, CancellationToken, Task> seed) where TContext : DbContext
        {
            // Design-time tooling constructs the host to find the DbContext. Letting the hosted service run
            // then would have `dotnet ef migrations add` try to reach a database, which is why generating a
            // migration without a running Postgres would otherwise fail.
            if (ShouldSkip())
                return services;

            services.AddOpenTelemetry().WithTracing(tracing => tracing.AddSource(ActivitySourceName));

            return services.AddSingleton<IHostedService>(provider => new MigrationHostedService<TContext>(provider, seed));
        }
    }

    private static bool ShouldSkip()
    {
        var value = Environment.GetEnvironmentVariable(SkipVariable);

        if (!string.IsNullOrWhiteSpace(value)
            && (value is "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return Environment.GetCommandLineArgs()
            .Any(argument => argument.Contains("ef", StringComparison.OrdinalIgnoreCase)
                && argument.Contains("dotnet-ef", StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>
/// Migrates and seeds during the host's <em>starting</em> phase.
/// </summary>
/// <remarks>
/// <see cref="IHostedLifecycleService"/> rather than plain <see cref="IHostedService"/>, because the host
/// runs <c>StartingAsync</c> on every registered service before it runs <c>StartAsync</c> on any of them.
/// That is the only ordering guarantee available here. Hosted services otherwise start in registration order,
/// and <c>WebApplicationBuilder</c> registers Kestrel's before application code can add anything. So no
/// reordering at the call site can put migrations first.
/// </remarks>
internal sealed class MigrationHostedService<TContext>(
    IServiceProvider services,
    Func<TContext, IServiceProvider, CancellationToken, Task> seed) : IHostedLifecycleService
    where TContext : DbContext
{
    public async Task StartingAsync(CancellationToken cancellationToken)
    {
        using var scope = services.CreateScope();
        var provider = scope.ServiceProvider;
        var context = provider.GetRequiredService<TContext>();
        var logger = provider.GetRequiredService<ILogger<MigrationHostedService<TContext>>>();

        var target = DatabaseReachability.Describe(context.Database.GetConnectionString());

        await TracedAsync($"migrate {typeof(TContext).Name}", "Migrating", async () =>
        {
            await DatabaseReachability.WaitAsync(
                async token =>
                {
                    // The connection itself, not through the context: its retrying strategy would spend its own
                    // attempts before the wait could name the host.
                    var connection = context.Database.GetDbConnection();
                    await connection.OpenAsync(token);
                    await connection.CloseAsync();
                },
                target, logger, DatabaseReachability.Patience, Task.Delay, cancellationToken);

            await EnsureHistoryTableAsync(context, cancellationToken);

            var pending = (await context.Database.GetPendingMigrationsAsync(cancellationToken)).ToList();

            if (pending.Count > 0)
            {
                logger.LogInformation(
                    "Applying {Count} migration(s) to {Context}: {Migrations}",
                    pending.Count, typeof(TContext).Name, string.Join(", ", pending));

                await context.Database.MigrateAsync(cancellationToken);
            }
        });

        // A span of its own, begun once the migration's has ended. Everything the seed writes carries the trace it
        // was written under, the workflows it owes among them, and each workflow passes it on to the work it causes.
        // Under the migration's span, a sample's first builds and every sync after them would read as one trace with
        // a migration at its root.
        await TracedAsync($"seed {typeof(TContext).Name}", "Seeding", () => seed(context, provider, cancellationToken));

        async Task TracedAsync(string name, string doing, Func<Task> work)
        {
            using var activity = MigrationExtensions.Source.StartActivity(name);

            try
            {
                await work();
            }
            catch (Exception exception)
            {
                // Rethrown deliberately: a service running against a schema it was not built for corrupts data
                // rather than merely failing, so refusing to start is the safer outcome.
                activity?.SetStatus(ActivityStatusCode.Error);
                logger.LogCritical(
                    exception, "{Doing} {Context} at {Target} failed; the service will not start.", doing, typeof(TContext).Name, target);
                throw;
            }
        }
    }


    /// <summary>
    /// Creates the migrations-history table if it is absent, before anything reads it.
    /// </summary>
    /// <remarks>
    /// Only to stop a first run from reporting two failures that are not real failures. EF reads the history table
    /// optimistically: it issues the <c>SELECT</c> and handles the "relation does not exist" error, rather than
    /// spending a round trip to ask first. So on an empty database both <c>GetPendingMigrationsAsync</c> and
    /// <c>MigrateAsync</c> log a failed <c>DbCommand</c> at <b>error</b> level and then go on successfully.
    /// <para>
    /// It is better to remove these entries than to explain them. The first start of any deployment is exactly when
    /// somebody is watching the logs, and two error-level entries naming a failed SQL command make the deployment
    /// look broken. Suppressing the log event instead would hide every real command failure for the life of the
    /// context. That is a much worse price for a cosmetic problem.
    /// </para>
    /// <para>
    /// Safe to run against a populated database: the script EF generates is <c>CREATE TABLE IF NOT
    /// EXISTS</c>, so it is idempotent and races between replicas resolve in the database. It also changes
    /// nothing about what follows — <c>MigrateAsync</c> finds an empty history and applies everything, which
    /// is what it would have concluded anyway.
    /// </para>
    /// </remarks>
    private static async Task EnsureHistoryTableAsync(TContext context, CancellationToken cancellationToken)
    {
        var history = context.GetService<IHistoryRepository>();

        // Run unconditionally rather than asking first. IHistoryRepository.ExistsAsync answers *true* against
        // a database with no tables at all — it is optimistic in exactly the way the SELECT below is, which
        // is the whole reason this method exists — so guarding on it skips the create precisely when it is
        // needed. Measured, not assumed: probing a freshly created database returned true.
        //
        // The script is a single `CREATE TABLE IF NOT EXISTS`, so running it on every start costs one cheap
        // no-op against an existing schema, and two replicas racing resolve in the database.
        await context.Database.ExecuteSqlRawAsync(
            history.GetCreateIfNotExistsScript(), cancellationToken);
    }

    // The rest of the lifecycle is nothing to this service: the work is done before anything else starts,
    // and there is nothing to unwind.
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
