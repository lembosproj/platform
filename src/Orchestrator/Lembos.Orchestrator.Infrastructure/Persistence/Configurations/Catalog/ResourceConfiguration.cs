using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Resources;
using Lembos.Orchestrator.Infrastructure.Persistence.Converters;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Catalog;

internal sealed class ResourceConfiguration : IEntityTypeConfiguration<Resource>
{
    public void Configure(EntityTypeBuilder<Resource> builder)
    {
        builder.ConfigureCatalogShape("Resources");
        builder.ConfigureOwnershipAndAudit();

        builder.Property(resource => resource.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(resource => resource.BlueprintId).IsRequired();

        builder.Ignore(entity => entity.Dependencies);
        builder.Property<List<CatalogDependency>>("_dependencies")
            .HasColumnName("Dependencies")
            .HasConversion(
                new ValueObjectConverters.CatalogDependencyListConverter(),
                new ValueObjectConverters.CatalogDependencyListComparer())
            .IsRequired();

        builder.HasOne(resource => resource.SoftwareSystem)
            .WithMany()
            .HasForeignKey(resource => resource.SoftwareSystemId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired();

        builder.HasIndex(resource => resource.SoftwareSystemId);
        builder.HasIndex(resource => resource.BlueprintId);
        builder.HasIndex(resource => resource.Status);
    }
}
