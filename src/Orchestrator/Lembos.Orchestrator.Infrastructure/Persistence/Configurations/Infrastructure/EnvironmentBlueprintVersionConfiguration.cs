using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Infrastructure.Persistence.Converters;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Infrastructure;

/// <summary>What only an environment blueprint's version holds, in columns of the versions' one table.</summary>
internal sealed class EnvironmentBlueprintVersionConfiguration : IEntityTypeConfiguration<EnvironmentBlueprintVersion>
{
    public void Configure(EntityTypeBuilder<EnvironmentBlueprintVersion> builder)
    {
        // What each slot builds, a record per tool in one JSON column as the version's own tool is.
        builder.Property(version => version.SlotTool)
            .HasColumnName("SlotTool")
            .HasConversion(
                new ValueObjectConverters.NullablePolymorphicConverter<BlueprintTool>(),
                new ValueObjectConverters.NullablePolymorphicComparer<BlueprintTool>());
        builder.Ignore(version => version.HasSlotLevel);

        // The targets it generates, read whole with the version and never queried apart from it, so serialised
        // rather than given a table.
        builder.Ignore(version => version.GeneratesTargets);
        builder.Property<List<TargetGeneration>>("_generatesTargets")
            .HasColumnName("GeneratesTargets")
            .HasConversion(
                new ValueObjectConverters.TargetGenerationListConverter(),
                new ValueObjectConverters.TargetGenerationListComparer())
            .IsRequired();

        builder.Ignore(version => version.PublishedOutputs);

        // Read whole with the version, and only ever looked up by the name a reader asks for — so serialised, as
        // the targets are.
        builder.Ignore(version => version.OutputFallbacks);
        builder.Property<List<OutputFallback>>("_outputFallbacks")
            .HasColumnName("OutputFallbacks")
            .HasConversion(
                new ValueObjectConverters.OutputFallbackListConverter(),
                new ValueObjectConverters.OutputFallbackListComparer())
            .IsRequired();

        builder.Ignore(version => version.Dimensions);
        builder.Property<List<DimensionDefinition>>("_dimensions")
            .HasColumnName("Dimensions")
            .HasConversion(
                new ValueObjectConverters.DimensionListConverter(),
                new ValueObjectConverters.DimensionListComparer())
            .IsRequired();
    }
}
