using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Lembos.Orchestrator.Infrastructure.Persistence;

/// <summary>Design-time factory, used only by <c>dotnet ef</c>.</summary>
/// <remarks>
/// Infrastructure has no composition root, and the API project's configuration should not shape the schema. The
/// connection string is a placeholder: <c>dotnet ef</c> needs a provider to emit the right DDL, not a reachable
/// database.
/// </remarks>
public sealed class OrchestratorDbContextFactory : IDesignTimeDbContextFactory<OrchestratorDbContext>
{
    private const string DesignTimeConnectionString =
        "Host=localhost;Port=5432;Database=lembos-orchestrator;Username=postgres;Password=postgres";

    public OrchestratorDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("ORCHESTRATOR_DB")
            ?? DesignTimeConnectionString;

        var options = new DbContextOptionsBuilder<OrchestratorDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory"))
            .Options;

        return new OrchestratorDbContext(options);
    }
}
