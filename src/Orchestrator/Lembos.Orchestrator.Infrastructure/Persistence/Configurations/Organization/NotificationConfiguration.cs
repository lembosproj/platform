using Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Organization;

internal sealed class NotificationConfiguration : IEntityTypeConfiguration<Notification>
{
    public void Configure(EntityTypeBuilder<Notification> builder)
    {
        builder.ToTable("Notifications");
        builder.HasKey(notification => notification.Id);

        builder.Property(notification => notification.RecipientId).IsRequired();
        builder.Property(notification => notification.Topic).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(notification => notification.Scope).HasMaxLength(Notification.ScopeMaxLength).IsRequired();
        builder.Property(notification => notification.Title).HasMaxLength(Notification.TitleMaxLength).IsRequired();
        builder.Property(notification => notification.Summary).HasMaxLength(Notification.SummaryMaxLength).IsRequired();
        builder.Property(notification => notification.Settlement).HasMaxLength(Notification.SettlementMaxLength);
        builder.Ignore(notification => notification.IsRead);
        builder.Ignore(notification => notification.IsSettled);

        builder.OwnsOne(notification => notification.Opens, page =>
        {
            page.Property(value => value.Type).HasColumnName("OpensType").HasMaxLength(64).IsRequired();
            page.Property(value => value.Id).HasColumnName("OpensId").IsRequired();
            page.Property(value => value.Name).HasColumnName("OpensName").HasMaxLength(256);
            page.Property(value => value.Slot).HasColumnName("OpensSlot").HasMaxLength(128);
            page.Property(value => value.GroupExecutionId).HasColumnName("OpensGroupExecutionId");
            page.Property(value => value.ReleaseId).HasColumnName("OpensReleaseId");
            page.Property(value => value.Version).HasColumnName("OpensVersion").HasMaxLength(128);
        });
        builder.Navigation(notification => notification.Opens).IsRequired();

        // One entry per person per scope: the same question asked again is the same entry, brought back (ADR019).
        builder.HasIndex(notification => new { notification.RecipientId, notification.Scope }).IsUnique();

        // An inbox read newest first, and settled across its recipients by scope.
        builder.HasIndex(notification => new { notification.RecipientId, notification.RaisedAt });
        builder.HasIndex(notification => notification.Scope);
    }
}
