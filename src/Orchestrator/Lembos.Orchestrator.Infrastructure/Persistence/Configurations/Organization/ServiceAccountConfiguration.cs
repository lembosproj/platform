using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.Aggregates.Organization.ServiceAccount;
using Lembos.Orchestrator.Infrastructure.Persistence.Converters;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Organization;

internal sealed class ServiceAccountConfiguration : IEntityTypeConfiguration<ServiceAccount>
{
    public void Configure(EntityTypeBuilder<ServiceAccount> builder)
    {
        // No ToTable and no HasKey: both come from Principal, whose table this shares.
        builder.Property(account => account.HasUnboundedReach).IsRequired();
        builder.Property(account => account.ReachesWholeOrganization).IsRequired();
        builder.Property(account => account.RequiresDelegation).IsRequired();

        // Unique where present. One client id must never resolve to two principals, for the same reason
        // Identity keeps it unique on its side: the token's subject is looked up by it.
        builder.Property(account => account.ClientId).HasMaxLength(100);
        builder.HasIndex(account => account.ClientId)
            .IsUnique()
            .HasFilter("\"ClientId\" IS NOT NULL");

        // A real foreign key, restricted, as every other owned entity's is: a group that still answers for a
        // machine is not deleted out from under it. Unlike the scope grant below, which must survive its group.
        builder.HasOne<Group>()
            .WithMany()
            .HasForeignKey(account => account.OwnerGroupId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.Ignore(account => account.IsDeclared);
        builder.Ignore(account => account.AwaitsProvisioning);

        // Public material, as JSON. Read whole and replaced whole on Identity's side, so a table would only
        // add a join to the one read that needs it.
        builder.Ignore(account => account.Keys);
        builder.Property<List<ServiceAccountKey>>("_keys")
            .HasColumnName("PublicKeys")
            .HasConversion(new ValueObjectConverters.ServiceAccountKeyListConverter(), new ValueObjectConverters.ServiceAccountKeyListComparer())
            .IsRequired();

        // Stored as a converted list rather than a join table to Group. The grant is over a subtree by id,
        // and deliberately does not cascade with the group's own lifecycle — a group being deleted must not
        // silently change what an integration can reach without anyone approving it.
        builder.Ignore(account => account.ScopeGroupIds);
        builder.Property<List<Guid>>("_scopeGroupIds")
            .HasColumnName("ScopeGroupIds")
            .HasConversion(new ValueObjectConverters.GuidListConverter(), new ValueObjectConverters.GuidListComparer())
            .IsRequired();
    }
}
