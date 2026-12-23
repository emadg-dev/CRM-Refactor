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

        builder.Property(activity => activity.Title)
            .HasMaxLength(200)
            .IsRequired();

        builder.Property(activity => activity.CreatedAt)
            .HasDefaultValueSql("SYSUTCDATETIME()");
    }
}