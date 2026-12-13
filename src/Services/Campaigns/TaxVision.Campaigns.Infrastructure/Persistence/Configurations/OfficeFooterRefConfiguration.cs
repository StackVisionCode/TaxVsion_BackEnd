using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Campaigns.Domain.Offices;

namespace TaxVision.Campaigns.Infrastructure.Persistence.Configurations;

public sealed class OfficeFooterRefConfiguration : IEntityTypeConfiguration<OfficeFooterRef>
{
    public void Configure(EntityTypeBuilder<OfficeFooterRef> builder)
    {
        builder.ToTable("OfficeFooterRefs");
        builder.HasKey(o => o.TenantId);
        builder.Property(o => o.TenantId).ValueGeneratedNever();
        builder.Property(o => o.OfficeName).HasMaxLength(200);
        builder.Property(o => o.PostalAddress).HasMaxLength(500);
        builder.Property(o => o.ReplyToEmail).HasMaxLength(320);
        builder.Property(o => o.ProfileVersion).IsRequired();
        builder.Property(o => o.UpdatedAtUtc).IsRequired();
    }
}
