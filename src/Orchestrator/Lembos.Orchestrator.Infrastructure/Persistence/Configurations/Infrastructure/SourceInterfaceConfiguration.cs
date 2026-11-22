using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.SourceInterfaces;
using Lembos.Orchestrator.Infrastructure.Persistence.Converters;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Infrastructure;

/// <summary>
/// What a module declares, as tables: one observation per version and level, and a row per input and output. So a
/// chart's hundreds of values arrive a batch at a time, without rewriting one document per batch.
/// </summary>
internal sealed class SourceInterfaceConfiguration : IEntityTypeConfiguration<SourceInterface>
{
    public void Configure(EntityTypeBuilder<SourceInterface> builder)
    {
        builder.ToTable("SourceInterfaces");
        builder.HasKey(observation => observation.Id);
        builder.ConfigureAuditSlot();

        builder.Property(observation => observation.Level).HasConversion<string>().HasMaxLength(16);
        builder.Property(observation => observation.ReadFrom).HasMaxLength(4096);
        builder.Property(observation => observation.Digest).HasMaxLength(256);
        builder.Property(observation => observation.State).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(observation => observation.Message).HasMaxLength(4000);
        builder.Property(observation => observation.ImportForSource).HasMaxLength(4096);
        builder.Ignore(observation => observation.PendingImport);

        // A workload's version has one interface, at no level: one null is still the one interface.
        builder.HasIndex(observation => new { observation.BlueprintVersionId, observation.Level }).IsUnique().AreNullsDistinct(false);

        // Gone with the version: a discarded draft's reading describes nothing anyone can import into.
        builder.HasOne<BlueprintVersion>()
            .WithMany()
            .HasForeignKey(observation => observation.BlueprintVersionId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.OwnsMany(observation => observation.Inputs, input =>
        {
            input.ToTable("SourceInterfaceInputs");
            input.WithOwner().HasForeignKey("SourceInterfaceId");
            input.Property<int>("Id");
            input.HasKey("Id");

            input.Property(value => value.Name).HasMaxLength(256).IsRequired();
            input.Property(value => value.Order).IsRequired();
            input.Property(value => value.TypeSchema);
            input.Property(value => value.Required).IsRequired();
            input.Property(value => value.Description).HasMaxLength(4000);
            input.Property(value => value.DefaultJson);
        });

        builder.OwnsMany(observation => observation.Outputs, output =>
        {
            output.ToTable("SourceInterfaceOutputs");
            output.WithOwner().HasForeignKey("SourceInterfaceId");
            output.Property<int>("Id");
            output.HasKey("Id");

            output.Property(value => value.Name).HasMaxLength(256).IsRequired();
            output.Property(value => value.Order).IsRequired();
            output.Property(value => value.TypeSchema);
            output.Property(value => value.Description).HasMaxLength(4000);
            output.Property(value => value.Sensitive).IsRequired();
        });

        // A handful, arriving whole with the reading's start, so one JSON column rather than a table of rows.
        builder.Ignore(observation => observation.Providers);
        builder.Ignore(observation => observation.ProviderReading);
        builder.Property<List<ProviderRequirement>>("_providers")
            .HasColumnName("Providers")
            .HasConversion(
                new ValueObjectConverters.ProviderRequirementListConverter(),
                new ValueObjectConverters.ProviderRequirementListComparer())
            .IsRequired();

        builder.Navigation(observation => observation.Inputs).UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.Navigation(observation => observation.Outputs).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}
