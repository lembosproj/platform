using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Delivery;

internal sealed class FoundationInstanceConfiguration : IEntityTypeConfiguration<FoundationInstance>
{
    public void Configure(EntityTypeBuilder<FoundationInstance> builder) =>
        // One landing zone per environment: every slot of it stands on the same one. Keyed with the type so it stays
        // apart from the table's own index on the environment.
        builder.HasIndex(instance => new { instance.EnvironmentRef, instance.Type })
            .IsUnique()
            .HasFilter("\"Type\" = 'Foundation'")
            .HasDatabaseName("IX_Instances_Foundations_EnvironmentRef");
}
