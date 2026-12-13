using TaxVision.Wallet.Domain.Pricing;

namespace TaxVision.Wallet.Application.Pricing;

/// <summary>Catálogo de precios versionado (global de plataforma). La versión vigente = mayor Version
/// publicada con EffectiveFromUtc ≤ ahora.</summary>
public interface IPriceBookRepository
{
    Task<PriceBookVersion?> GetActiveVersionAsync(CancellationToken ct = default);

    /// <summary>Mayor número de versión existente (0 si no hay ninguna) — para numerar la siguiente.</summary>
    Task<int> GetMaxVersionAsync(CancellationToken ct = default);

    /// <summary>Últimas versiones (vigente, pasadas y programadas), la más nueva primero.</summary>
    Task<IReadOnlyList<PriceBookVersion>> ListVersionsAsync(int take, CancellationToken ct = default);

    /// <summary>Oficinas con monedero: a quienes se avisa una suba (PW-15). Cruza todos los tenants.</summary>
    Task<IReadOnlyList<Guid>> ListOfficesWithWalletAsync(CancellationToken ct = default);

    Task AddVersionAsync(PriceBookVersion version, CancellationToken ct = default);
}
