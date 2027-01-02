using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Infrastructure.Persistence.Converters;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Automation;

/// <summary>
/// A workflow at instances stores nothing beyond a workflow's row. Its instance step groups are some of its groups,
/// read from the list the base type maps.
/// </summary>
internal sealed class InstanceWorkflowConfiguration : IEntityTypeConfiguration<InstanceWorkflow>
{
    public void Configure(EntityTypeBuilder<InstanceWorkflow> builder)
    {
        builder.Ignore(workflow => workflow.InstanceStepGroups);
        builder.Ignore(workflow => workflow.GatePhase);
        builder.Ignore(workflow => workflow.DrainStepGroups);
        builder.Ignore(workflow => workflow.DestinationStepGroups);
        builder.Ignore(workflow => workflow.EntryGates);
        builder.Ignore(workflow => workflow.WalksPath);
        builder.Ignore(workflow => workflow.IsQueued);
    }
}

internal sealed class DraftVersionPreviewWorkflowConfiguration : IEntityTypeConfiguration<DraftVersionPreviewWorkflow>
{
    public void Configure(EntityTypeBuilder<DraftVersionPreviewWorkflow> builder)
    {
        builder.Ignore(workflow => workflow.DraftVersionRef);
        builder.Property(workflow => workflow.DraftContentHash).HasMaxLength(128);
    }
}

internal sealed class ReleaseWorkflowConfiguration : IEntityTypeConfiguration<ReleaseWorkflow>
{
    public void Configure(EntityTypeBuilder<ReleaseWorkflow> builder)
    {
        builder.Property(workflow => workflow.ReachedProductionAt);
        builder.Property(workflow => workflow.SpecVersionRef)
            .HasConversion(new ValueObjectConverters.NullableEntityRefConverter())
            .HasMaxLength(128);
        builder.Property(workflow => workflow.ArtifactRef)
            .HasConversion(new ValueObjectConverters.NullableEntityRefConverter())
            .HasMaxLength(128);
        builder.Property(workflow => workflow.Name).HasMaxLength(255);
        builder.Property(workflow => workflow.Description).HasMaxLength(4000);
        builder.Property(workflow => workflow.AbandonedAt);
        builder.Property(workflow => workflow.AbandonedById);
        builder.Property(workflow => workflow.AbandonReason).HasMaxLength(2000);
        builder.Ignore(workflow => workflow.Redeploys);

        // A release is found by its name, which is unique among releases (ADR015).
        builder.HasIndex(workflow => workflow.Name).IsUnique().HasFilter("\"Name\" IS NOT NULL");
    }
}

internal sealed class DrainWorkflowConfiguration : IEntityTypeConfiguration<DrainWorkflow>
{
    public void Configure(EntityTypeBuilder<DrainWorkflow> builder)
    {
        builder.Ignore(workflow => workflow.Drain);
        builder.Ignore(workflow => workflow.KeepsSlot);
    }
}

internal sealed class TeardownWorkflowConfiguration : IEntityTypeConfiguration<TeardownWorkflow>
{
    public void Configure(EntityTypeBuilder<TeardownWorkflow> builder) =>
        builder.Property(workflow => workflow.Reason).HasMaxLength(TeardownWorkflow.MaxReasonLength).IsRequired();
}
