using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;
using Lembos.Orchestrator.Infrastructure.Persistence.Converters;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Catalog;

internal sealed class ComponentConfiguration : IEntityTypeConfiguration<Component>
{
    public void Configure(EntityTypeBuilder<Component> builder)
    {
        builder.ConfigureCatalogShape("Components");
        builder.ConfigureOwnershipAndAudit();

        builder.Property(component => component.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(component => component.Lifecycle)
            .HasConversion(new ValueObjectConverters.LifecycleStageConverter())
            .HasColumnName("Lifecycle")
            .HasMaxLength(32)
            .IsRequired();

        // The blueprint IS the component's type (ADR004), so the reference is required. No FK is
        // declared: Blueprint lives in another Module and is not part of this aggregate's boundary, and
        // the handler already resolves it to validate its type.
        builder.Property(component => component.BlueprintId).IsRequired();

        builder.Ignore(entity => entity.Dependencies);
        builder.Property<List<CatalogDependency>>("_dependencies")
            .HasColumnName("Dependencies")
            .HasConversion(
                new ValueObjectConverters.CatalogDependencyListConverter(),
                new ValueObjectConverters.CatalogDependencyListComparer())
            .IsRequired();

        builder.HasOne(component => component.SoftwareSystem)
            .WithMany()
            .HasForeignKey(component => component.SoftwareSystemId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired();

        builder.HasOne(component => component.ParentComponent)
            .WithMany()
            .HasForeignKey(component => component.ParentComponentId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(component => component.SoftwareSystemId);
        builder.HasIndex(component => component.ParentComponentId);
        builder.HasIndex(component => component.BlueprintId);
        builder.HasIndex(component => component.Status);
    }
}
