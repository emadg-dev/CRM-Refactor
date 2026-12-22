using CRM.Core.Enitites;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Crm.Infrastructure.Configurations;

public class CntContactConfiguration : IEntityTypeConfiguration<CntContact>
{
    public void Configure(EntityTypeBuilder<CntContact> builder)
    {
        builder.ToTable("cntContact");
        builder.Property(x => x.Id).ValueGeneratedNever();
    }
}