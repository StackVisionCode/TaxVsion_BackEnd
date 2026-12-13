using TaxVision.Referrals.Domain.Rewards;

namespace TaxVision.Referrals.Application.Abstractions;

/// <summary>Fila única con las reglas de reversa de premios (D-90).</summary>
public interface IReferralReversalSettingsRepository
{
    Task<ReferralReversalSettings?> GetAsync(CancellationToken ct = default);

    Task<ReferralReversalSettings?> GetForUpdateAsync(CancellationToken ct = default);

    Task AddAsync(ReferralReversalSettings settings, CancellationToken ct = default);
}

public static class ReferralReversalSettingsRepositoryExtensions
{
    /// <summary>Las reglas vigentes; sin fila, los valores de inicio (60 días y 3 intentos).</summary>
    public static async Task<ReferralReversalSettings> CurrentAsync(
        this IReferralReversalSettingsRepository repository,
        CancellationToken ct = default
    ) => await repository.GetAsync(ct) ?? ReferralReversalSettings.Defaults();
}
