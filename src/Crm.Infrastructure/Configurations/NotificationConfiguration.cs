using CRM.Core.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CRM.Infrastructure.Configurations;

public class NotificationConfiguration : IEntityTypeConfiguration<Notification>
{
    public void Configure(EntityTypeBuilder<Notification> builder)
    {
        builder.ToTable("Notification");

        builder.HasKey(notification => notification.Id);

        builder.Property(notification => notification.CreatedAt)
            .HasDefaultValueSql("SYSUTCDATETIME()");

        builder.HasIndex(notification => notification.ActivityId)
            .IsUnique();

        builder.HasOne<CrmActivity>()
            .WithMany()
            .HasForeignKey(notification => notification.ActivityId)
            .OnDelete(DeleteBehavior.NoAction);
    }
}
