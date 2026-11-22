using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Infrastructure.Persistence.Converters;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Delivery;

internal sealed class EnvironmentVersionConfiguration : IEntityTypeConfiguration<EnvironmentVersion>
{
    public void Configure(EntityTypeBuilder<EnvironmentVersion> builder)
    {
        builder.ToTable("EnvironmentVersions");
        builder.HasKey(version => version.Id);

        builder.Property(version => version.VersionTag).HasMaxLength(64).IsRequired();
        builder.Property(version => version.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(version => version.ContentHash).HasMaxLength(128);
        builder.Property(version => version.Description).HasMaxLength(4000);
        builder.Property(version => version.DeprecationReason).HasMaxLength(1000);
        builder.Property(version => version.WithdrawalReason).HasMaxLength(1000);

        // Indexed because it answers "which environments pin this blueprint version" — what a platform team asks
        // before retiring one.
        builder.Property(version => version.BlueprintVersionRef)
            .HasConversion(new ValueObjectConverters.EntityRefConverter())
            .HasColumnName("BlueprintVersionRef")
            .HasMaxLength(128)
            .IsRequired();

        builder.HasIndex(version => version.BlueprintVersionRef)
            .HasDatabaseName("IX_EnvironmentVersions_BlueprintVersionRef");

        // The targets the work in this environment reaches, named rather than matched: a handful, read whole with the
        // version, so one JSON column as its slots are.
        builder.Ignore(version => version.Targets);
        builder.Property<List<EnvironmentTarget>>("_targets")
            .HasColumnName("Targets")
            .HasConversion(
                new ValueObjectConverters.EnvironmentTargetListConverter(),
                new ValueObjectConverters.EnvironmentTargetListComparer())
            .IsRequired();

        builder.Property(version => version.AllowsCrossTargetSlots).IsRequired();

        builder.Ignore(version => version.RequiredCapabilities);
        builder.Property<List<string>>("_requiredCapabilities")
            .HasColumnName("RequiredCapabilities")
            .HasConversion(
                new ValueObjectConverters.StringListConverter(),
                new ValueObjectConverters.StringListComparer())
            .IsRequired();

        builder.Ignore(version => version.Slots);
        builder.Property<List<SlotDefinition>>("_slots")
            .HasColumnName("Slots")
            .HasConversion(
                new ValueObjectConverters.SlotDefinitionListConverter(),
                new ValueObjectConverters.SlotDefinitionListComparer())
            .IsRequired();

        builder.Ignore(version => version.DeclaredOutputs);
        builder.Ignore(version => version.DeclaredOutputNames);
        builder.Property<List<EnvironmentOutput>>("_declaredOutputs")
            .HasColumnName("DeclaredOutputs")
            .HasConversion(
                new ValueObjectConverters.EnvironmentOutputListConverter(),
                new ValueObjectConverters.EnvironmentOutputListComparer())
            .IsRequired();

        // Serialised into a column rather than given a table, unlike a spec version's values. The
        // table there exists for one reason — "which spec versions read this catalogue entry" has to
        // be an indexed lookup, and a field inside a serialised collection cannot carry an index. No
        // such question is asked of an environment's own substrate values: they are read whole when a
        // realisation resolves, and nothing searches across environments for one. A second table for
        // the same CLR type would also make InputValue map two ways, which EF resolves by
        // applying whichever configuration ran last.
        builder.Ignore(version => version.InputValues);
        builder.Property<List<InputValue>>("_inputValues")
            .HasColumnName("InputValues")
            .HasConversion(
                new ValueObjectConverters.InputValueListConverter(),
                new ValueObjectConverters.InputValueListComparer())
            .IsRequired();

        builder.HasIndex(version => new { version.OwnerEntityId, version.VersionTag })
            .IsUnique()
            .HasDatabaseName("IX_EnvironmentVersions_OwnerEntityId_VersionTag");
    }
}
