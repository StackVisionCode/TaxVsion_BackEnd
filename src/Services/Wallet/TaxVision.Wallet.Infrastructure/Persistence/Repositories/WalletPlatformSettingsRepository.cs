using Microsoft.EntityFrameworkCore;
using TaxVision.Wallet.Application.Platform;
using TaxVision.Wallet.Domain.Platform;

namespace TaxVision.Wallet.Infrastructure.Persistence.Repositories;

public sealed class WalletPlatformSettingsRepository(WalletDbContext db) : IWalletPlatformSettingsRepository
{
    public Task<WalletPlatformSettings?> GetAsync(CancellationToken ct = default) =>
        db
            .WalletPlatformSettings.AsNoTracking()
            .SingleOrDefaultAsync(settings => settings.Id == WalletPlatformSettings.SingletonId, ct);

    public Task<WalletPlatformSettings?> GetForUpdateAsync(CancellationToken ct = default) =>
        db.WalletPlatformSettings.SingleOrDefaultAsync(
            settings => settings.Id == WalletPlatformSettings.SingletonId,
            ct
        );

    public async Task AddAsync(WalletPlatformSettings settings, CancellationToken ct = default) =>
        await db.WalletPlatformSettings.AddAsync(settings, ct);
}
