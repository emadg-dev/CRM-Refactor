using CRM.Core.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CRM.Infrastructure.Configurations;

public class CrmActivityConfiguration : IEntityTypeConfiguration<CrmActivity>
{
    public void Configure(EntityTypeBuilder<CrmActivity> builder)
    {
        builder.ToTable("crmActivity");
        builder.HasKey(activity => activity.Id);
        builder.Property(activity => activity.Title).HasMaxLength(200).IsRequired();
        builder.Property(activity => activity.CreatedAt).HasDefaultValueSql("SYSUTCDATETIME()");
        builder.Property(activity => activity.RequestKey).HasMaxLength(200)
            .UseCollation("Latin1_General_100_BIN2");
        builder.Property(activity => activity.RequestHash).HasMaxLength(64)
            .IsUnicode(false).IsFixedLength();
        builder.HasIndex(activity => new { activity.TenantId, activity.RequestKey })
            .IsUnique().HasDatabaseName("UX_crmActivity_TenantId_RequestKey")
            .HasFilter("[RequestKey] IS NOT NULL");
        builder.HasOne<Tenant>().WithMany().HasForeignKey(activity => activity.TenantId)
            .OnDelete(DeleteBehavior.NoAction);

        // Keep the Contact relationship independent from Tenant ownership.
        // Tenant isolation for reads is provided by the global query filters.
        builder.HasOne<CntContact>()
            .WithMany()
            .HasForeignKey(activity => activity.ContactId)
            .OnDelete(DeleteBehavior.NoAction);
    }
}
