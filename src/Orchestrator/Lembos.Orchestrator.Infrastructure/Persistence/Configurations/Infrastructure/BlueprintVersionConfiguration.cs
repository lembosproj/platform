using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Infrastructure.Persistence.Converters;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Infrastructure;

internal sealed class BlueprintVersionConfiguration : IEntityTypeConfiguration<BlueprintVersion>
{
    public void Configure(EntityTypeBuilder<BlueprintVersion> builder)
    {
        builder.ToTable("BlueprintVersions");
        builder.HasKey(version => version.Id);

        builder.Property(version => version.VersionTag).HasMaxLength(64).IsRequired();
        builder.Property(version => version.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(version => version.ContentHash).HasMaxLength(128);
        builder.Property(version => version.Description).HasMaxLength(4000);
        builder.Property(version => version.DeprecationReason).HasMaxLength(1000);
        builder.Property(version => version.WithdrawalReason).HasMaxLength(1000);

        // One table, a type per blueprint type: a version is told apart by the type of the blueprint it belongs to.
        builder.HasDiscriminator<string>("BlueprintType")
            .HasValue<EnvironmentBlueprintVersion>(nameof(BlueprintType.Environment))
            .HasValue<ComponentBlueprintVersion>(nameof(BlueprintType.Component))
            .HasValue<ResourceBlueprintVersion>(nameof(BlueprintType.Resource));
        builder.Property<string>("BlueprintType").HasMaxLength(32);

        builder.Property(version => version.AvailabilityStatus)
            .HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(version => version.AvailabilityMessage).HasMaxLength(2000);
        builder.Property(version => version.OwnArtifactAvailability).HasConversion<string>().HasMaxLength(32);
        builder.Property(version => version.OwnArtifactMessage).HasMaxLength(2000);
        builder.Property(version => version.SlotArtifactAvailability).HasConversion<string>().HasMaxLength(32);
        builder.Property(version => version.SlotArtifactMessage).HasMaxLength(2000);
        builder.Property(version => version.ResolvedDigest).HasMaxLength(256);
        builder.Property(version => version.CheckRequestedAt);
        builder.Ignore(version => version.IsCheckPending);
        builder.Ignore(version => version.OwnLevel);
        builder.Ignore(version => version.Levels);

        // The artifact it is built from, how its tool applies it, and the inputs and outputs of what it builds, read whole
        // with the version: a record per tool in one JSON column. Nothing asks a question of one row, and a version
        // without its contract is not one anyone can resolve. What filters on a source narrows by the version's other
        // columns first.
        builder.Property(version => version.Tool)
            .HasConversion(
                new ValueObjectConverters.PolymorphicConverter<BlueprintTool>(),
                new ValueObjectConverters.PolymorphicComparer<BlueprintTool>())
            .IsRequired();

        // A coordinate on trial, kept apart from the source until a check finds it (ADR018). One JSON column, written by
        // its type as a tool's own source is: nothing queries inside it.
        builder.Property(version => version.CandidateSource)
            .HasColumnName("CandidateSource")
            .HasConversion(
                new ValueObjectConverters.NullablePolymorphicConverter<BlueprintArtifactSource>(),
                new ValueObjectConverters.NullablePolymorphicComparer<BlueprintArtifactSource>());

        builder.Property(version => version.CandidateLevel).HasConversion<string>().HasMaxLength(16);
        builder.Property(version => version.CandidateStatus).HasConversion<string>().HasMaxLength(32);
        builder.Property(version => version.CandidateMessage).HasMaxLength(2000);
        builder.Ignore(version => version.IsCandidateCheckPending);

        // One version tag per blueprint: a duplicate would make a pinned version ambiguous, which is the
        // one thing a pin must never be.
        builder.HasIndex(version => new { version.OwnerEntityId, version.VersionTag })
            .IsUnique()
            .HasDatabaseName("IX_BlueprintVersions_OwnerEntityId_VersionTag");

        // The prober's work list is "published, not checked since X", so it is indexed as such.
        builder.HasIndex(version => new { version.Status, version.AvailabilityCheckedAt });
    }
}
