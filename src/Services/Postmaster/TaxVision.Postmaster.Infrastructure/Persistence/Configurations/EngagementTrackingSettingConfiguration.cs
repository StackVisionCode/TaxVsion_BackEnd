using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Postmaster.Domain.Feedback;

namespace TaxVision.Postmaster.Infrastructure.Persistence.Configurations;

public sealed class EngagementTrackingSettingConfiguration : IEntityTypeConfiguration<EngagementTrackingSetting>
{
    public void Configure(EntityTypeBuilder<EngagementTrackingSetting> builder)
    {
        builder.ToTable("EngagementTrackingSettings");
        builder.HasKey(setting => setting.TenantId);
        builder.Property(setting => setting.TenantId).ValueGeneratedNever();
    }
}
