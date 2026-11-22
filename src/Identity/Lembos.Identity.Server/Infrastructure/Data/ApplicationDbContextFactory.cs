using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Lembos.Identity.Server.Infrastructure.Data;

/// <summary>Design-time factory, used only by <c>dotnet ef</c>.</summary>
/// <remarks>
/// Building the context through the web host would need Redis, service discovery and the OpenIddict server, which the
/// tooling cannot reach. The connection string is a placeholder: <c>dotnet ef</c> needs a provider to know what SQL to
/// write, not a reachable database.
/// </remarks>
public sealed class ApplicationDbContextFactory : IDesignTimeDbContextFactory<ApplicationDbContext>
{
    private const string DesignTimeConnectionString =
        "Host=localhost;Port=5432;Database=lembos-identity;Username=postgres;Password=postgres";

    public ApplicationDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("IDENTITY_DB")
                               ?? DesignTimeConnectionString;

        // The base context reads the store schema version from IdentityOptions while building the model, and
        // there is no container here to read them from. Supplying them is what puts AspNetUserPasskeys in the
        // migration; without it the tooling maps the v1 schema and the passkey endpoints write to a table
        // that was never created.
        var services = new ServiceCollection();
        services.AddOptions<IdentityOptions>()
            .Configure(identity => identity.Stores.SchemaVersion = ApplicationDbContext.IdentitySchemaVersion);

        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory"))
            // The OpenIddict entity sets are configured by the host in Program.cs, so the design-time context
            // has to opt into them too or the generated schema would be missing every table the authorization
            // server writes to.
            .UseOpenIddict()
            .UseApplicationServiceProvider(services.BuildServiceProvider())
            .Options;

        return new ApplicationDbContext(options);
    }
}
