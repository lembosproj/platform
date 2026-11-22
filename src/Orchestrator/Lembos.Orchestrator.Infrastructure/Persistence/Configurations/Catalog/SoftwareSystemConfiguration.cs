using Lembos.Orchestrator.Domain.Aggregates.Catalog.SoftwareSystems;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Catalog;

internal sealed class SoftwareSystemConfiguration : IEntityTypeConfiguration<SoftwareSystem>
{
    public void Configure(EntityTypeBuilder<SoftwareSystem> builder)
    {
        builder.ConfigureCatalogShape("SoftwareSystems");
        builder.ConfigureOwnershipAndAudit();

        builder.Property(system => system.Status).HasConversion<string>().HasMaxLength(32).IsRequired();

        builder.HasOne(system => system.BusinessDomain)
            .WithMany()
            .HasForeignKey(system => system.BusinessDomainId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(system => system.BusinessDomainId);
        builder.HasIndex(system => system.Status);
    }
}
