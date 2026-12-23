using CRM.Core.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CRM.Infrastructure.Configurations;

public class OutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    public void Configure(EntityTypeBuilder<OutboxMessage> builder)
    {
        builder.ToTable("OutboxMessage");

        builder.HasKey(message => message.Id);

        builder.Property(message => message.EventId)
            .HasDefaultValueSql("NEWSEQUENTIALID()");

        builder.Property(message => message.EventType)
            .HasMaxLength(200)
            .IsRequired();

        builder.Property(message => message.Payload)
            .IsRequired()
            .HasColumnType("nvarchar(max)");

        builder.Property(message => message.CreatedAt)
            .HasDefaultValueSql("SYSUTCDATETIME()");

        builder.Property(message => message.AttemptCount)
            .HasDefaultValue(0);

        builder.Property(message => message.LastError)
            .HasMaxLength(2000);

        builder.HasIndex(message => message.EventId)
            .IsUnique();

        builder.HasIndex(message => new { message.ActivityId, message.EventType })
            .IsUnique();

        builder.HasIndex(message => message.CreatedAt)
            .HasDatabaseName("IX_OutboxMessage_Pending")
            .HasFilter("[PublishedAt] IS NULL");

        builder.HasOne<CrmActivity>()
            .WithMany()
            .HasForeignKey(message => message.ActivityId)
            .OnDelete(DeleteBehavior.NoAction);
    }
}
