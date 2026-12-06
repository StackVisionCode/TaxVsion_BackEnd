using TaxVision.Wallet.Application.Platform;
using TaxVision.Wallet.Domain.Platform;

namespace TaxVision.Wallet.Tests.TestDoubles;

/// <summary>Ajustes de plataforma de Wallet en memoria; por defecto con la fila sembrada.</summary>
public sealed class FakeWalletPlatformSettingsRepository : IWalletPlatformSettingsRepository
{
    public WalletPlatformSettings? Settings { get; set; } = WalletPlatformSettings.Defaults();

    public Task<WalletPlatformSettings?> GetAsync(CancellationToken ct = default) => Task.FromResult(Settings);

    public Task<WalletPlatformSettings?> GetForUpdateAsync(CancellationToken ct = default) => Task.FromResult(Settings);

    public Task AddAsync(WalletPlatformSettings settings, CancellationToken ct = default)
    {
        Settings = settings;
        return Task.CompletedTask;
    }
}
