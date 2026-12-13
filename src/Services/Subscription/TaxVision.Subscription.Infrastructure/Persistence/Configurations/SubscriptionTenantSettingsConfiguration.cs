using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Subscription.Domain.Settings;

namespace TaxVision.Subscription.Infrastructure.Persistence.Configurations;

public sealed class SubscriptionTenantSettingsConfiguration : IEntityTypeConfiguration<SubscriptionTenantSettings>
{
    public void Configure(EntityTypeBuilder<SubscriptionTenantSettings> builder)
    {
        builder.ToTable("SubscriptionTenantSettings");
        builder.HasKey(settings => settings.Id);
        builder.HasIndex(settings => settings.TenantId).IsUnique();

        builder.Property(settings => settings.MaxSeatsAllowed);
        builder.Property(settings => settings.AllowAddons).IsRequired();
        builder.Property(settings => settings.PauseSeatRenewalsWhenBaseSuspended).IsRequired();
    }
}
