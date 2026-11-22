using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Infrastructure.Persistence.Converters;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Automation;

/// <summary>
/// What a provision, release or teardown step group works on, in columns they share. So one question about an
/// instance's groups is one query of one table.
/// </summary>
internal sealed class InstanceStepGroupConfiguration : IEntityTypeConfiguration<InstanceStepGroup>
{
    public void Configure(EntityTypeBuilder<InstanceStepGroup> builder)
    {
        builder.Property(group => group.Level).HasConversion<string>().HasMaxLength(32).IsRequired();
        // Empty for a release's group until its destination is entered, which is when its placement is made or found.
        builder.Property(group => group.InstanceRef)
            .HasConversion(new ValueObjectConverters.NullableEntityRefConverter())
            .HasMaxLength(128);
        builder.Property(group => group.EnvironmentRef)
            .HasConversion(new ValueObjectConverters.EntityRefConverter())
            .HasMaxLength(128).IsRequired();
        builder.Property(group => group.SlotName).HasMaxLength(63).IsRequired();
        builder.Property(group => group.Tool).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(group => group.BlueprintVersionRef)
            .HasConversion(new ValueObjectConverters.EntityRefConverter())
            .HasMaxLength(128).IsRequired();
        builder.Property(group => group.EnvironmentVersionRef)
            .HasConversion(new ValueObjectConverters.NullableEntityRefConverter())
            .HasMaxLength(128);
        builder.Property(group => group.SpecVersionRef)
            .HasConversion(new ValueObjectConverters.NullableEntityRefConverter())
            .HasMaxLength(128);
        builder.Ignore(group => group.PlanningStep);
        builder.Ignore(group => group.ChangingStep);
        builder.Ignore(group => group.ReadingStep);
    }
}

internal sealed class DrainStepGroupConfiguration : IEntityTypeConfiguration<DrainStepGroup>
{
    public void Configure(EntityTypeBuilder<DrainStepGroup> builder)
    {
        // Its own columns: the instance step groups' InstanceRef and SlotName mean the instance a tool works on.
        builder.Property(group => group.SlotRef)
            .HasColumnName("DrainedSlotRef")
            .HasConversion(new ValueObjectConverters.EntityRefConverter())
            .HasMaxLength(128).IsRequired();
        builder.Property(group => group.SlotName).HasColumnName("DrainedSlotName").HasMaxLength(63).IsRequired();
        builder.Property(group => group.EndsSlot).IsRequired();
    }
}

internal sealed class DestinationStepGroupConfiguration : IEntityTypeConfiguration<DestinationStepGroup>
{
    public void Configure(EntityTypeBuilder<DestinationStepGroup> builder)
    {
        // Columns of its own: the instance step groups' EnvironmentRef means where a tool works.
        builder.Property(group => group.NodeKey).HasColumnName("DestinationNodeKey").HasMaxLength(128);
        builder.Property(group => group.EnvironmentRef)
            .HasColumnName("DestinationEnvironmentRef")
            .HasConversion(new ValueObjectConverters.EntityRefConverter())
            .HasMaxLength(128).IsRequired();
        builder.Property(group => group.IsProduction).IsRequired();
        builder.Property(group => group.Leaves).IsRequired();
        builder.Property(group => group.Exits).IsRequired();
    }
}

internal sealed class TeardownStepGroupConfiguration : IEntityTypeConfiguration<TeardownStepGroup>
{
    public void Configure(EntityTypeBuilder<TeardownStepGroup> builder)
    {
        builder.Property(group => group.Grace);
        builder.Property(group => group.SnapshotBeforeDestroy).IsRequired();
    }
}

internal sealed class ReleaseStepGroupConfiguration : IEntityTypeConfiguration<ReleaseStepGroup>
{
    public void Configure(EntityTypeBuilder<ReleaseStepGroup> builder)
    {
        builder.Property(group => group.ArtifactRef)
            .HasConversion(new ValueObjectConverters.NullableEntityRefConverter())
            .HasMaxLength(128);
        builder.Property(group => group.RollbackTo)
            .HasConversion(new ValueObjectConverters.NullableEntityRefConverter())
            .HasMaxLength(128);
        builder.Ignore(group => group.IsRollback);
    }
}
