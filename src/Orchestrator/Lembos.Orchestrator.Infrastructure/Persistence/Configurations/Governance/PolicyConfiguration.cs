using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence.Converters;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Governance;

internal sealed class PolicyConfiguration : IEntityTypeConfiguration<Policy>
{
    public void Configure(EntityTypeBuilder<Policy> builder)
    {
        builder.ToTable("Policies");
        builder.HasKey(policy => policy.Id);
        builder.ConfigureQualifiedName("Policies");
        builder.ConfigureOwnershipAndAudit();

        builder.Property(policy => policy.Category).HasConversion<string>().HasMaxLength(48).IsRequired();
        builder.Property(policy => policy.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(policy => policy.Description).HasMaxLength(4000);

        // Scope is read as a whole when deciding whether a policy applies, never filtered on in SQL, so it
        // is stored as JSON rather than as two child tables.
        builder.OwnsOne(policy => policy.Scope, scope =>
        {
            scope.Ignore(value => value.EntityTypes);
            scope.Ignore(value => value.SpecificEntities);
            scope.Property<List<string>>("_entityTypes")
                .HasColumnName("ScopeEntityTypes")
                .HasConversion(new ValueObjectConverters.StringListConverter(), new ValueObjectConverters.StringListComparer())
                .IsRequired();
            scope.Property<List<EntityRef>>("_specificEntities")
                .HasColumnName("ScopeSpecificEntities")
                .HasConversion(new ValueObjectConverters.EntityRefListConverter(), new ValueObjectConverters.EntityRefListComparer())
                .IsRequired();
        });

        // PolicyScope.Everything is all-defaults by design — "applies to everything" is a real scope, not a
        // missing one — so the owned reference has to be required or it round-trips as null.
        builder.Navigation(policy => policy.Scope).IsRequired();

        builder.HasMany(policy => policy.Versions)
            .WithOne()
            .HasForeignKey(version => version.OwnerEntityId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.UseFieldAccess(nameof(Policy.Versions));

        builder.HasIndex(policy => policy.Status);
        builder.HasIndex(policy => policy.Category);
    }
}
