using CRM.Core.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CRM.Infrastructure.Configurations;

public class CntContactConfiguration : IEntityTypeConfiguration<CntContact>
{
    public void Configure(EntityTypeBuilder<CntContact> builder)
    {
        builder.ToTable("cntContact");
        builder.HasKey(contact => contact.Id);
        builder.Property(contact => contact.Id).ValueGeneratedNever();

        builder.HasOne<Tenant>().WithMany().HasForeignKey(contact => contact.TenantId)
            .OnDelete(DeleteBehavior.NoAction);
    }
}
