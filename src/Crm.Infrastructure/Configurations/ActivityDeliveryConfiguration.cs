using CRM.Core.Entities;
using CRM.Core.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CRM.Infrastructure.Configurations;

public class ActivityDeliveryConfiguration : IEntityTypeConfiguration<ActivityDelivery>
{
    public void Configure(EntityTypeBuilder<ActivityDelivery> builder)
    {
        builder.ToTable("ActivityDelivery");

        builder.HasKey(delivery => new { delivery.ActivityId, delivery.Channel });

        builder.Property(delivery => delivery.Status)
            .HasDefaultValue(DeliveryStatus.Pending);

        builder.Property(delivery => delivery.AttemptCount)
            .HasDefaultValue(0);

        builder.Property(delivery => delivery.CreatedAt)
            .HasDefaultValueSql("SYSUTCDATETIME()");

        builder.Property(delivery => delivery.LastError)
            .HasMaxLength(2000);

        builder.HasOne<CrmActivity>()
            .WithMany()
            .HasForeignKey(delivery => delivery.ActivityId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
