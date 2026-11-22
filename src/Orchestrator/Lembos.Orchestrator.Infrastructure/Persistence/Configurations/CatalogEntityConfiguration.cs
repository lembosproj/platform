using Lembos.Orchestrator.Domain.Aggregates;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Organization;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence.Converters;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations;

/// <summary>The mapping every Catalog aggregate shares: qualified name, metadata, ownership, audit slot.</summary>
/// <remarks>
/// Extension methods rather than a base configuration class, because Api derives from <c>VersionedCatalogEntity</c> and
/// the other four from <c>CatalogEntity</c>, the split that <see cref="ICatalogEntity"/> bridges.
/// </remarks>
internal static class CatalogEntityConfiguration
{
    /// <remarks>
    /// A collection exposed as <c>AsReadOnly()</c> returns a new wrapper on every call, so EF must use the backing
    /// field. Otherwise it adds entities to a wrapper that is thrown away, and the change is lost. A many-to-many
    /// relationship is a skip navigation, which <c>FindNavigation</c> does not return, so both types are checked. An
    /// unknown name throws while the model is built, not at the first write.
    /// </remarks>
    internal static void UseFieldAccess<T>(this EntityTypeBuilder<T> builder, string navigationName)
        where T : class
    {
        if (builder.Metadata.FindNavigation(navigationName) is { } navigation)
        {
            navigation.SetPropertyAccessMode(PropertyAccessMode.Field);
            return;
        }

        if (builder.Metadata.FindSkipNavigation(navigationName) is { } skipNavigation)
        {
            skipNavigation.SetPropertyAccessMode(PropertyAccessMode.Field);
            return;
        }

        throw new InvalidOperationException(
            $"{typeof(T).Name}.{navigationName} is not a mapped navigation, so field access cannot be "
            + "configured for it. Writes through the read-only wrapper would be lost.");
    }

    /// <summary>Maps an owned <c>QualifiedName</c> to two real columns with a unique index.</summary>
    /// <remarks>
    /// Two columns, because the name is looked up, filtered and unique. The database enforces uniqueness as well as the
    /// handler, because two callers that race to create the same name would both pass a check in the application. Takes
    /// a selector, so Blueprint and ExecutionTarget can reuse it without being <see cref="ICatalogEntity"/>.
    /// </remarks>
    internal static void ConfigureQualifiedName<T>(
        this EntityTypeBuilder<T> builder,
        string tableName) where T : class, IHasQualifiedName
    {
        builder.OwnsOne(entity => entity.Name, name =>
        {
            name.Property(qualified => qualified.Namespace).HasColumnName("Namespace").HasMaxLength(63).IsRequired();
            name.Property(qualified => qualified.Name).HasColumnName("Name").HasMaxLength(63).IsRequired();
        });

        // Required so EF materialises the owned reference even when every scalar is at its default. An
        // all-default owned type is otherwise read back as null, which NULLs columns declared NOT NULL.
        builder.Navigation(entity => entity.Name).IsRequired();

        builder.OwnsOne(entity => entity.Name)
            .HasIndex(QualifiedNameColumns.Namespace, QualifiedNameColumns.Name)
            .IsUnique()
            .HasDatabaseName($"IX_{tableName}_QualifiedName");
    }

    internal static void ConfigureCatalogShape<T>(this EntityTypeBuilder<T> builder, string tableName)
        where T : class, ICatalogEntity
    {
        builder.ToTable(tableName);
        builder.HasKey(entity => entity.Id);
        builder.ConfigureQualifiedName(tableName);

        builder.OwnsOne(entity => entity.Metadata, metadata =>
        {
            metadata.Property(value => value.Description).HasColumnName("Description").HasMaxLength(4000);
            // The AsReadOnly() projections are not mappable; the backing fields below are.
            metadata.Ignore(value => value.Tags);
            metadata.Ignore(value => value.Links);
            metadata.Property<List<string>>("_tags")
                .HasColumnName("Tags")
                .HasConversion(new ValueObjectConverters.StringListConverter(), new ValueObjectConverters.StringListComparer())
                .IsRequired();
            metadata.Property<List<EntityLink>>("_links")
                .HasColumnName("Links")
                .HasConversion(new ValueObjectConverters.EntityLinkListConverter(), new ValueObjectConverters.EntityLinkListComparer())
                .IsRequired();
        });

        // CatalogMetadata.Empty carries a null description and empty collections — required, or an entity
        // created without metadata would fail on its own NOT NULL tag and link columns.
        builder.Navigation(entity => entity.Metadata).IsRequired();
    }

    /// <summary>The audit slot and its concurrency token.</summary>
    /// <remarks>
    /// Separate from ownership, because not every aggregate has an owner: a workflow records an action, so it has the
    /// slot and the token but no <c>OwnerId</c>. The token matters most for a group execution, because Temporal
    /// activities race to complete its steps.
    /// </remarks>
    internal static void ConfigureAuditSlot<T>(this EntityTypeBuilder<T> builder)
        where T : AuditableEntity<Principal>
    {
        builder.Property(entity => entity.ConcurrencyToken).IsConcurrencyToken();
        builder.Property(entity => entity.CreatedAt).IsRequired();

        builder.HasOne(entity => entity.CreatedBy)
            .WithMany()
            .HasForeignKey(entity => entity.CreatedById)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(entity => entity.LastModifiedBy)
            .WithMany()
            .HasForeignKey(entity => entity.LastModifiedById)
            .OnDelete(DeleteBehavior.Restrict);
    }

    /// <summary>
    /// Ownership on top of the audit slot, restricted rather than cascading. Deleting a Group must not delete
    /// everything it owns, and reach cannot be worked out for an owner that no longer exists.
    /// </summary>
    internal static void ConfigureOwnershipAndAudit<T>(this EntityTypeBuilder<T> builder)
        where T : AuditableEntity<Principal>, IOwnedEntity<Group>
    {
        builder.ConfigureAuditSlot();

        builder.HasOne(entity => entity.Owner)
            .WithMany()
            .HasForeignKey(entity => entity.OwnerId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired();
    }

    private static class QualifiedNameColumns
    {
        internal const string Namespace = "Namespace";
        internal const string Name = "Name";
    }
}
