using Lembos.Orchestrator.Domain.Aggregates.Organization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Organization;

/// <summary>The shared shape of every principal, and the hierarchy's root.</summary>
/// <remarks>
/// One table for the hierarchy, because every audit join reaches a principal without caring about its type. So columns
/// of one subtype are nullable in the database, and rules such as "only a person may be Invited" are guards in the
/// domain.
/// </remarks>
internal sealed class PrincipalConfiguration : IEntityTypeConfiguration<Principal>
{
    public void Configure(EntityTypeBuilder<Principal> builder)
    {
        builder.ToTable("Principals");
        builder.HasKey(principal => principal.Id);

        builder.Property(principal => principal.Name).HasMaxLength(200).IsRequired();
        builder.Property(principal => principal.Description).HasMaxLength(4000);
        builder.Property(principal => principal.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(principal => principal.ConcurrencyToken).IsConcurrencyToken();

        // Self-referencing, and Restrict on purpose: a principal that authored anything cannot be deleted
        // out from under the trail it left. Archiving is the supported way to retire one.
        builder.HasOne(principal => principal.CreatedBy)
            .WithMany()
            .HasForeignKey(principal => principal.CreatedById)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(principal => principal.LastModifiedBy)
            .WithMany()
            .HasForeignKey(principal => principal.LastModifiedById)
            .OnDelete(DeleteBehavior.Restrict);

        // Roles belong to the principal, not the person: permissions are answered identically for a machine.
        // A plain join — removing an assignment must never delete the role.
        builder.HasMany(principal => principal.Roles)
            .WithMany()
            .UsingEntity(join => join.ToTable("PrincipalRoles"));
        builder.UseFieldAccess(nameof(Principal.Roles));
    }
}
