using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Auth.Domain.Tenants;

namespace TaxVision.Auth.Infrastructure.Persistence.Configurations;

/// <summary>CP-09 (D-91): una sola fila (<c>Id = "global"</c>) con los días de descarga del portal tras el cierre.</summary>
public sealed class ClosedOfficePortalPolicyConfiguration : IEntityTypeConfiguration<ClosedOfficePortalPolicy>
{
    public void Configure(EntityTypeBuilder<ClosedOfficePortalPolicy> builder)
    {
        builder.ToTable("ClosedOfficePortalPolicies");
        builder.HasKey(policy => policy.Id);
        builder.Property(policy => policy.Id).HasMaxLength(16).ValueGeneratedNever();
        builder.Property(policy => policy.DownloadDays).IsRequired();
        builder.Property(policy => policy.UpdatedAtUtc).IsRequired();
        builder.Property(policy => policy.UpdatedBy).IsRequired();
        builder.Property(policy => policy.Version).IsRowVersion();
    }
}
