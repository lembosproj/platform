using Lembos.Orchestrator.Domain.Aggregates.Catalog.BusinessDomains;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Catalog;

internal sealed class BusinessDomainConfiguration : IEntityTypeConfiguration<BusinessDomain>
{
    public void Configure(EntityTypeBuilder<BusinessDomain> builder)
    {
        builder.ConfigureCatalogShape("BusinessDomains");
        builder.ConfigureOwnershipAndAudit();

        builder.Property(domain => domain.Type).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(domain => domain.Status).HasConversion<string>().HasMaxLength(32).IsRequired();

        // Restrict, not cascade: deleting a parent must not take a subtree of the org chart with it.
        builder.HasOne(domain => domain.ParentBusinessDomain)
            .WithMany()
            .HasForeignKey(domain => domain.ParentBusinessDomainId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(domain => domain.ParentBusinessDomainId);
        builder.HasIndex(domain => domain.Status);
    }
}
