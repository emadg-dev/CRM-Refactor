using CRM.Core.Entities;
using CRM.Core.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CRM.Infrastructure.Configurations;

public sealed class TenantWebhookEndpointConfiguration : IEntityTypeConfiguration<TenantWebhookEndpoint>
{
    public void Configure(EntityTypeBuilder<TenantWebhookEndpoint> builder)
    {
        builder.ToTable("TenantWebhookEndpoint");

        builder.HasKey(endpoint => endpoint.TenantId);

        builder.Property(endpoint => endpoint.Url)
            .HasMaxLength(2048)
            .IsRequired();

        builder.Property(endpoint => endpoint.AuthenticationType)
            .HasDefaultValue(WebhookAuthenticationType.None);

        builder.Property(endpoint => endpoint.CreatedAt)
            .HasDefaultValueSql("SYSUTCDATETIME()");

        builder.Property(endpoint => endpoint.UpdatedAt)
            .HasDefaultValueSql("SYSUTCDATETIME()");

        builder.HasOne<Tenant>()
            .WithOne()
            .HasForeignKey<TenantWebhookEndpoint>(endpoint => endpoint.TenantId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
