using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Infrastructure;

internal sealed class BlueprintConfiguration : IEntityTypeConfiguration<Blueprint>
{
    public void Configure(EntityTypeBuilder<Blueprint> builder)
    {
        builder.ToTable("Blueprints");
        builder.HasKey(blueprint => blueprint.Id);
        builder.ConfigureQualifiedName("Blueprints");
        builder.ConfigureOwnershipAndAudit();

        // One table, a type per blueprint type, told apart by the type each already stores.
        builder.Property(blueprint => blueprint.Type).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.HasDiscriminator(blueprint => blueprint.Type)
            .HasValue<EnvironmentBlueprint>(BlueprintType.Environment)
            .HasValue<ComponentBlueprint>(BlueprintType.Component)
            .HasValue<ResourceBlueprint>(BlueprintType.Resource);
        builder.Property(blueprint => blueprint.ToolType).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(blueprint => blueprint.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(blueprint => blueprint.Description).HasMaxLength(4000);
        builder.Property(blueprint => blueprint.DeprecationReason).HasMaxLength(1000);
        builder.Property(blueprint => blueprint.ArchiveReason).HasMaxLength(1000);

        // Versions are inside the aggregate, so they cascade with it — nothing outside holds one
        // independently, and a instance pins a version id it resolved through the blueprint.
        builder.HasMany(blueprint => blueprint.Versions)
            .WithOne()
            .HasForeignKey(version => version.OwnerEntityId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.UseFieldAccess(nameof(Blueprint.Versions));

        builder.HasIndex(blueprint => blueprint.Type);
        builder.HasIndex(blueprint => blueprint.Status);
    }
}
