using Lembos.Orchestrator.Domain.Aggregates;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Users;
using Lembos.Orchestrator.Infrastructure.Persistence.Converters;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Organization;

internal sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> builder)
    {
        // No ToTable and no HasKey: both come from Principal, which this shares a table with.
        builder.Property(user => user.Email).HasMaxLength(320).IsRequired();

        // Email is the identity the Identity Server keys accounts on, so a duplicate would give one
        // account two platform users racing for it.
        builder.HasIndex(user => user.Email).IsUnique();

        builder.Ignore(entity => entity.Tags);
        builder.Ignore(entity => entity.Links);
        builder.Property<List<string>>("_tags")
            .HasColumnName("Tags")
            .HasConversion(new ValueObjectConverters.StringListConverter(), new ValueObjectConverters.StringListComparer())
            .IsRequired();
        builder.Property<List<EntityLink>>("_links")
            .HasColumnName("Links")
            .HasConversion(new ValueObjectConverters.EntityLinkListConverter(), new ValueObjectConverters.EntityLinkListComparer())
            .IsRequired();

        builder.UseFieldAccess(nameof(User.Groups));
    }
}
