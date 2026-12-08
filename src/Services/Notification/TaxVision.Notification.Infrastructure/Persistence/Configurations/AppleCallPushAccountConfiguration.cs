using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Notification.Domain.Pushing;

namespace TaxVision.Notification.Infrastructure.Persistence.Configurations;

public sealed class AppleCallPushAccountConfiguration : IEntityTypeConfiguration<AppleCallPushAccount>
{
    public void Configure(EntityTypeBuilder<AppleCallPushAccount> builder)
    {
        builder.ToTable("AppleCallPushAccounts");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.KeyId).HasMaxLength(10).IsRequired();
        builder.Property(x => x.TeamId).HasMaxLength(10).IsRequired();
        builder.Property(x => x.BundleId).HasMaxLength(AppleCallPushAccount.MaxBundleIdLength).IsRequired();
        // .p8 cifrado (base64).
        builder.Property(x => x.ProtectedKey).HasMaxLength(2000).IsRequired();
        builder.Property(x => x.RowVersion).IsRowVersion();
    }
}
