using TaxVision.Referrals.Application.Abstractions;
using TaxVision.Referrals.Domain.Rewards;

namespace TaxVision.Growth.Tests.Application.Fakes;

/// <summary>Reglas de reversa en memoria; sin fila, los handlers usan los valores de inicio.</summary>
internal sealed class InMemoryReferralReversalSettingsRepository(ReferralReversalSettings? settings = null)
    : IReferralReversalSettingsRepository
{
    internal ReferralReversalSettings? Settings { get; private set; } = settings;

    public Task<ReferralReversalSettings?> GetAsync(CancellationToken ct = default) => Task.FromResult(Settings);

    public Task<ReferralReversalSettings?> GetForUpdateAsync(CancellationToken ct = default) =>
        Task.FromResult(Settings);

    public Task AddAsync(ReferralReversalSettings settings, CancellationToken ct = default)
    {
        Settings = settings;
        return Task.CompletedTask;
    }
}
