using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Infrastructure.Persistence.Converters;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Delivery;

internal sealed class SlotInstanceConfiguration : IEntityTypeConfiguration<SlotInstance>
{
    public void Configure(EntityTypeBuilder<SlotInstance> builder)
    {
        builder.Property(instance => instance.SlotName).HasColumnName("SlotName").HasMaxLength(63).IsRequired();

        // Whether work may land here. The instance's rather than its environment version's, since cordoning or draining
        // a slot builds nothing. Named for the slot, as the one table holds every kind of instance.
        builder.Property(instance => instance.State)
            .HasColumnName("SlotState").HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(instance => instance.DrainingUntil);
        builder.Property(instance => instance.StateReason)
            .HasColumnName("SlotStateReason").HasMaxLength(SlotInstance.MaxStateReasonLength);
        builder.Property(instance => instance.StateChangedAt).HasColumnName("SlotStateChangedAt");

        // The binding: every target it was bound to, read whole with it, so one JSON column.
        builder.Ignore(instance => instance.Targets);
        builder.Property<List<EnvironmentTarget>>("_targets")
            .HasColumnName("Targets")
            .HasConversion(
                new ValueObjectConverters.EnvironmentTargetListConverter(),
                new ValueObjectConverters.EnvironmentTargetListComparer())
            .IsRequired();

        builder.Ignore(instance => instance.RealizationOutputs);
        builder.Property<List<EnvironmentOutput>>("_realizationOutputs")
            .HasColumnName("RealizationOutputs")
            .HasConversion(
                new ValueObjectConverters.EnvironmentOutputListConverter(),
                new ValueObjectConverters.EnvironmentOutputListComparer())
            .IsRequired();

        // Derived comparisons, not columns: a stored copy would be a second answer that could
        // disagree with the one the aggregate computes.
        builder.Ignore(instance => instance.IsStanding);
        builder.Ignore(instance => instance.IsSchedulable);

        // The natural key: an environment and a slot *name*, which is what survives a republish. Only among slots:
        // the placements in a slot share its name and are not slots.
        builder.HasIndex(instance => new { instance.EnvironmentRef, instance.SlotName })
            .IsUnique()
            .HasFilter("\"Type\" = 'Slot'")
            .HasDatabaseName("IX_Instances_Slots_EnvironmentRef_SlotName");
    }
}
