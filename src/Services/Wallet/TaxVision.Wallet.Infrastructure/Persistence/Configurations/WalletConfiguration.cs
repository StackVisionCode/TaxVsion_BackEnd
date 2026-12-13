using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace TaxVision.Wallet.Infrastructure.Persistence.Configurations;

public sealed class WalletConfiguration : IEntityTypeConfiguration<Domain.Wallet.Wallet>
{
    public void Configure(EntityTypeBuilder<Domain.Wallet.Wallet> builder)
    {
        // Invariante defendida en la BD: Posted >= Held >= 0; solo un monedero congelado puede deber (PW-09).
        builder.ToTable(
            "Wallets",
            t =>
                t.HasCheckConstraint(
                    "CK_Wallets_Balances",
                    "([PostedMicros] >= [HeldMicros] OR [Status] = 'Frozen') AND [HeldMicros] >= 0"
                )
        );
        builder.HasKey(w => w.Id);
        builder.Property(w => w.Id).ValueGeneratedNever();
        builder.Property(w => w.TenantId).IsRequired();
        builder.Property(w => w.Currency).HasMaxLength(8).IsRequired();
        builder.Property(w => w.PostedMicros).IsRequired();
        builder.Property(w => w.HeldMicros).IsRequired();
        builder.Property(w => w.RewardMicros).IsRequired();
        builder.Property(w => w.FrozenForNegativeBalance).IsRequired();
        builder.Property(w => w.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(w => w.UpdatedAtUtc).IsRequired();
        builder.Property(w => w.RowVersion).IsRowVersion();
        builder.Ignore(w => w.AvailableMicros); // computada: Posted − Held
        builder.Ignore(w => w.ShortfallMicros);
        builder.Ignore(w => w.DomainEvents);

        // Un monedero por (tenant, moneda).
        builder.HasIndex(w => new { w.TenantId, w.Currency }).IsUnique();
    }
}
