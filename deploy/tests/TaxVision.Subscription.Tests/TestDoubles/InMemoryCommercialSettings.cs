using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Domain.Settings;

namespace TaxVision.Subscription.Tests.TestDoubles;

/// <summary>La fila única de topes comerciales, en memoria.</summary>
internal sealed class InMemoryCommercialSettings(PlatformCommercialSettings? settings)
    : IPlatformCommercialSettingsRepository
{
    public Task<PlatformCommercialSettings?> GetAsync(CancellationToken ct = default) => Task.FromResult(settings);

    public Task<PlatformCommercialSettings?> GetForUpdateAsync(CancellationToken ct = default) =>
        Task.FromResult(settings);
}
