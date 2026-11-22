using Lembos.Orchestrator.Domain.Aggregates.Catalog.Apis;
using Lembos.Orchestrator.Infrastructure.Persistence.Converters;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Catalog;

internal sealed class ApiConfiguration : IEntityTypeConfiguration<Api>
{
    public void Configure(EntityTypeBuilder<Api> builder)
    {
        builder.ConfigureCatalogShape("Apis");
        builder.ConfigureOwnershipAndAudit();

        builder.Property(api => api.Type).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(api => api.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(api => api.Lifecycle)
            .HasConversion(new ValueObjectConverters.LifecycleStageConverter())
            .HasColumnName("Lifecycle")
            .HasMaxLength(32)
            .IsRequired();

        // An Api may exist without a system: a shared contract can be catalogued before anyone owns it.
        builder.HasOne(api => api.SoftwareSystem)
            .WithMany()
            .HasForeignKey(api => api.SoftwareSystemId)
            .OnDelete(DeleteBehavior.Restrict);

        // Spec versions are part of the Api aggregate, so they cascade with it — unlike the cross-Module
        // references above, nothing outside holds one independently.
        builder.HasMany(api => api.Versions)
            .WithOne()
            .HasForeignKey(version => version.OwnerEntityId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.UseFieldAccess(nameof(Api.Versions));

        builder.HasIndex(api => api.SoftwareSystemId);
        builder.HasIndex(api => api.Status);
    }
}
