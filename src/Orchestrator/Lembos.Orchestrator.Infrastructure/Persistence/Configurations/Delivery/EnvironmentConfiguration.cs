using Lembos.Orchestrator.Infrastructure.Persistence.Converters;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Environment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Delivery;

internal sealed class EnvironmentConfiguration : IEntityTypeConfiguration<Environment>
{
    public void Configure(EntityTypeBuilder<Environment> builder)
    {
        builder.ToTable("Environments");
        builder.HasKey(environment => environment.Id);
        builder.ConfigureQualifiedName("Environments");
        builder.ConfigureOwnershipAndAudit();

        builder.Property(environment => environment.Type).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(environment => environment.Stage)
            .HasConversion(new ValueObjectConverters.EnvironmentStageConverter())
            .HasColumnName("Stage")
            .HasMaxLength(32)
            .IsRequired();
        builder.Property(environment => environment.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(environment => environment.Description).HasMaxLength(4000);
        builder.Property(environment => environment.ArchiveReason).HasMaxLength(1000);
        builder.Property(environment => environment.ReleaseFreezeReason).HasMaxLength(2000);
        builder.Ignore(environment => environment.ReleasesFrozen);

        // Derived views over the effective version, not navigations — EF's conventions otherwise try
        // to materialise into the LINQ iterator they return, which has no Add.
        builder.Ignore(environment => environment.Slots);
        builder.Ignore(environment => environment.EffectiveVersion);

        builder.HasMany(environment => environment.Versions)
            .WithOne()
            .HasForeignKey(version => version.OwnerEntityId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.UseFieldAccess(nameof(Environment.Versions));

        builder.HasIndex(environment => environment.Status);
    }
}
