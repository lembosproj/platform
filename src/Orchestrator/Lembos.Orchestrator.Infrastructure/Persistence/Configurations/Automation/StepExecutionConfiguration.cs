using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Infrastructure.Persistence.Converters;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Automation;

internal sealed class StepExecutionConfiguration : IEntityTypeConfiguration<StepExecution>
{
    internal const string GroupExecutionIdColumn = "GroupExecutionId";

    public void Configure(EntityTypeBuilder<StepExecution> builder)
    {
        builder.ToTable("StepExecutions");
        builder.HasKey(step => step.Id);

        builder.Property<Guid>(GroupExecutionIdColumn);

        builder.Property(step => step.StepKey).HasMaxLength(64).IsRequired();
        builder.Property(step => step.Type).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(step => step.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(step => step.Error).HasMaxLength(4000);
        builder.Property(step => step.Reason).HasMaxLength(1000);
        builder.Ignore(step => step.IsEnded);
        builder.Ignore(step => step.HasPassed);

        // Copied from its step when the execution is made, so the group guards its own steps' order without its workflow.
        builder.Ignore(step => step.DependsOn);
        builder.Property<List<string>>("_dependsOn")
            .HasColumnName("DependsOn")
            .HasConversion(new ValueObjectConverters.StringListConverter(), new ValueObjectConverters.StringListComparer())
            .IsRequired();

        // What it found, read whole with the step: a record per step type in one JSON column, as a version's tool is.
        builder.Property(step => step.Report)
            .HasConversion(
                new ValueObjectConverters.NullablePolymorphicConverter<StepReport>(),
                new ValueObjectConverters.NullablePolymorphicComparer<StepReport>());

        // Where the transcript is stored, loaded with the step. The text itself is in the transcript store (ADR013).
        builder.Property(step => step.Transcript)
            .HasConversion(
                new ValueObjectConverters.NullablePolymorphicConverter<TranscriptSeal>(),
                new ValueObjectConverters.NullablePolymorphicComparer<TranscriptSeal>());

        // What retention left of the transcript: its beginning and end, and when and why the rest went (ADR013).
        builder.Property(step => step.TranscriptRemovedAt);
        builder.Property(step => step.TranscriptRemovalPolicy).HasMaxLength(200);
        builder.Property(step => step.TranscriptHead);
        builder.Property(step => step.TranscriptTail);
        builder.Property(step => step.TranscriptOmittedLines).IsRequired();

        // A report names its step by key within the group.
        builder.HasIndex(GroupExecutionIdColumn, nameof(StepExecution.StepKey)).IsUnique();
    }
}
