using Lembos.ServiceDefaults.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Lembos.Identity.Server.Infrastructure.Data;

internal static class SetupDataExtensions
{
    extension(IHostApplicationBuilder builder)
    {
        public void AddPersistence(Action<DbContextOptionsBuilder> dbContextOptions)
        {
            builder.AddNpgsqlDbContext<ApplicationDbContext>("identity-db",
                configureSettings: settings =>
                {
                    settings.DisableRetry = true;
                    settings.ConnectionString = PostgresConnectionStrings.WithoutGssEncryption(settings.ConnectionString);
                },
                configureDbContextOptions: options =>
                {
                    options.UseNpgsql(builder => builder.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery));
                    options.ConfigureWarnings(w => w.Throw(RelationalEventId.MultipleCollectionIncludeWarning));
                    dbContextOptions.Invoke(options);
                });
            builder.EnrichNpgsqlDbContext<ApplicationDbContext>(settings => settings.DisableRetry = true);

            builder.Services.AddMigration<ApplicationDbContext, ApplicationDbContextSeed>();

            builder.AddRedisDistributedCache("cache");
        }
    }
}
