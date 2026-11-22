using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Infrastructure.Persistence.Converters;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Delivery;

internal sealed class WorkloadInstanceConfiguration : IEntityTypeConfiguration<WorkloadInstance>
{
    public void Configure(EntityTypeBuilder<WorkloadInstance> builder)
    {
        builder.Property(instance => instance.SlotName).HasColumnName("SlotName").HasMaxLength(63).IsRequired();

        // A ref rather than an FK: the subject is in Catalog.
        builder.Property(instance => instance.SubjectRef)
            .HasConversion(new ValueObjectConverters.EntityRefConverter())
            .HasColumnName("SubjectRef").HasMaxLength(128).IsRequired();

        // Desired and Observed are the two halves the whole Module exists for, mapped side by side as real
        // columns so drift can be asked about in SQL rather than only in memory.
        builder.OwnsOne(instance => instance.Desired, desired =>
        {
            desired.Property(value => value.BlueprintVersionRef)
                .HasConversion(new ValueObjectConverters.EntityRefConverter())
                .HasColumnName("DesiredBlueprintVersionRef").HasMaxLength(128).IsRequired();
            desired.Property(value => value.ArtifactRef)
                .HasConversion(new ValueObjectConverters.NullableEntityRefConverter())
                .HasColumnName("DesiredArtifactRef").HasMaxLength(128);
            desired.Property(value => value.InstanceSpecVersionRef)
                .HasConversion(new ValueObjectConverters.NullableEntityRefConverter())
                .HasColumnName("DesiredInstanceSpecVersionRef").HasMaxLength(128);
            desired.Property(value => value.EnvironmentVersionRef)
                .HasConversion(new ValueObjectConverters.NullableEntityRefConverter())
                .HasColumnName("DesiredEnvironmentVersionRef").HasMaxLength(128);
            desired.Property(value => value.InputsJson).HasColumnName("DesiredInputs");
        });
        builder.Navigation(instance => instance.Desired).IsRequired();

        // What the latest drift check found, read with the deployment it checked: one record, not a history.
        builder.Property(instance => instance.DriftFinding)
            .HasConversion(new ValueObjectConverters.DriftFindingConverter())
            .HasColumnName("DriftFinding");

        builder.OwnsOne(instance => instance.Observed, observed =>
        {
            observed.Property(value => value.BlueprintVersionRef)
                .HasConversion(new ValueObjectConverters.NullableEntityRefConverter())
                .HasColumnName("ObservedBlueprintVersionRef").HasMaxLength(128);
            observed.Property(value => value.ArtifactRef)
                .HasConversion(new ValueObjectConverters.NullableEntityRefConverter())
                .HasColumnName("ObservedArtifactRef").HasMaxLength(128);
            observed.Property(value => value.InputsJson).HasColumnName("ObservedInputs");
            observed.Property(value => value.Health)
                .HasColumnName("ObservedHealth").HasConversion<string>().HasMaxLength(32).IsRequired();
            observed.Property(value => value.ReportedBy).HasColumnName("ObservedReportedBy").HasMaxLength(256);
        });
        // ObservedState.Nothing is all-defaults by design — "nothing observed yet" is a real state, not a
        // missing one.
        builder.Navigation(instance => instance.Observed).IsRequired();

        // The instance's identity: one subject, in one slot, of one environment.
        builder.HasIndex(instance => new { instance.SubjectRef, instance.EnvironmentRef, instance.SlotName })
            .IsUnique()
            .HasDatabaseName("IX_Instances_SubjectRef_EnvironmentRef_SlotName");
    }
}
