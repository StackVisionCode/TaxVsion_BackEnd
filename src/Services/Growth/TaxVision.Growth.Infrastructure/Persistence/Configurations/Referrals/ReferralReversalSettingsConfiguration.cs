using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Referrals.Domain.Rewards;

namespace TaxVision.Growth.Infrastructure.Persistence.Configurations.Referrals;

// Fila única de la plataforma (sin oficina); la migración siembra ReferralReversalSettings.Defaults().
public sealed class ReferralReversalSettingsConfiguration : IEntityTypeConfiguration<ReferralReversalSettings>
{
    public void Configure(EntityTypeBuilder<ReferralReversalSettings> builder)
    {
        builder.ToTable("ReferralReversalSettings", GrowthSchemas.Referrals);
        builder.HasKey(settings => settings.Id);
        builder.Property(settings => settings.Id).ValueGeneratedNever();
        builder.Property(settings => settings.ReversalWindowDays).IsRequired();
        builder.Property(settings => settings.MaxReversalAttempts).IsRequired();
        builder.Property(settings => settings.UpdatedByUserId).IsRequired();
        builder.Property(settings => settings.UpdatedAtUtc).HasColumnType("datetime2(7)").IsRequired();
        builder.HasData(ReferralReversalSettings.Defaults());
    }
}
