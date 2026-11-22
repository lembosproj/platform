using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Infrastructure.Persistence.Converters;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Delivery;

internal sealed class InstanceSpecConfiguration : IEntityTypeConfiguration<InstanceSpec>
{
    public void Configure(EntityTypeBuilder<InstanceSpec> builder)
    {
        builder.ToTable("InstanceSpecs");
        builder.HasKey(spec => spec.Id);
        builder.ConfigureOwnershipAndAudit();

        builder.Property(spec => spec.Type).HasConversion<string>().HasMaxLength(32).IsRequired();

        builder.Property(spec => spec.SubjectRef)
            .HasConversion(new ValueObjectConverters.EntityRefConverter())
            .HasColumnName("SubjectRef")
            .HasMaxLength(128)
            .IsRequired();

        // The release suspension: operational state on the spec, not a version of it (ADR015).
        builder.Ignore(spec => spec.ReleasesSuspended);
        builder.Property(spec => spec.ReleaseSuspensionReason).HasMaxLength(2000);
        builder.Ignore(spec => spec.SuspendedEnvironmentIds);
        builder.Property<List<Guid>>("_suspendedEnvironmentIds")
            .HasColumnName("SuspendedEnvironmentIds")
            .HasConversion(new ValueObjectConverters.GuidListConverter(), new ValueObjectConverters.GuidListComparer())
            .IsRequired();
        builder.Ignore(spec => spec.SuspendedStages);
        builder.Property<List<string>>("_suspendedStages")
            .HasColumnName("SuspendedStages")
            .HasConversion(new ValueObjectConverters.StringListConverter(), new ValueObjectConverters.StringListComparer())
            .IsRequired();

        builder.HasMany(spec => spec.Versions)
            .WithOne()
            .HasForeignKey(version => version.OwnerEntityId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.UseFieldAccess(nameof(InstanceSpec.Versions));

        // One spec per catalogue entry: two would make "what does this need" ambiguous.
        builder.HasIndex(spec => spec.SubjectRef)
            .IsUnique()
            .HasDatabaseName("IX_InstanceSpecs_SubjectRef");
    }
}
