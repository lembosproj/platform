using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence.Converters;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Delivery;

/// <summary>One value a spec version supplies for a blueprint parameter.</summary>
/// <remarks>
/// A table for the spec side only. A shared table with a nullable owner would give up the referential integrity that
/// makes a cascade delete correct.
/// </remarks>
internal sealed class InstanceSpecInputValueConfiguration : IEntityTypeConfiguration<InputValue>
{
    /// <summary>
    /// The field that a value's expression is stored through, as the impact query reads it. A property mapped to a
    /// private field carries the field's name, and its column keeps its own name.
    /// </summary>
    internal const string ReferenceScope = "_referenceScope";

    internal const string ReferencePath = "_referenceName";

    internal const string ReferenceTarget = "_referenceEntry";

    private const string LiteralJson = "_literalJson";

    private const string Template = "_template";

    private const string Derived = "_derived";

    private const string SecretVaultPath = "_secretVaultPath";

    private const string SecretKey = "_secretKey";

    private const string SecretVaultVersion = "_secretVaultVersion";

    public void Configure(EntityTypeBuilder<InputValue> builder)
    {
        builder.ToTable("InstanceSpecVersionInputValues");
        builder.HasKey(value => value.Id);

        builder.Property(value => value.Name).HasMaxLength(256).IsRequired();
        // Decomposed into columns rather than serialised, which is the entire point of the table: a column or a few per
        // case, those of one case set, read back as its record by the value itself.
        builder.Ignore(value => value.Expression);
        builder.Ignore(value => value.DependencyTarget);

        builder.Property<string?>(LiteralJson).HasColumnName("LiteralJson");
        builder.Property<string?>(Template).HasColumnName("Template").HasMaxLength(2000);
        builder.Property<string?>(Derived).HasColumnName("Derived").HasMaxLength(64);

        // A reference is its scope, the name it reads there, and for a dependency the entry.

        builder.Property<ValueReferenceScope?>(ReferenceScope)
            .HasColumnName("ReferenceScope").HasConversion<string>().HasMaxLength(32);

        builder.Property<string?>(ReferencePath)
            .HasColumnName("ReferencePath").HasMaxLength(512);

        builder.Property<EntityRef?>(ReferenceTarget)
            .HasColumnName("ReferenceTarget").HasMaxLength(128)
            .HasConversion(new ValueObjectConverters.NullableEntityRefConverter());

        // What makes the impact query a lookup. `LIKE '%customers-db%'` over every published spec version is both slow
        // and wrong, since a substring match cannot tell two similarly-named entries apart.
        builder.HasIndex(ReferenceTarget).HasDatabaseName("IX_InstanceSpecVersionInputValues_ReferenceTarget");

        // A pointer, not a secret, so stored as written (ADR014).
        builder.Property<string?>(SecretVaultPath).HasColumnName("SecretVaultPath").HasMaxLength(512);
        builder.Property<string?>(SecretKey).HasColumnName("SecretKey").HasMaxLength(256);
        builder.Property<string?>(SecretVaultVersion).HasColumnName("SecretVaultVersion").HasMaxLength(128);

        builder.HasIndex(value => new { value.OwnerVersionId, value.Name })
            .IsUnique()
            .HasDatabaseName("IX_InstanceSpecVersionInputValues_OwnerVersionId_Name");
    }
}
