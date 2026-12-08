using TaxVision.Mobile.Domain.Trips;

namespace TaxVision.Mobile.Application.Trips.Abstractions;

/// <summary>Catálogo de tasas del IRS con todas sus versiones.</summary>
public interface IStandardMileageRates
{
    /// <summary>El catálogo con la zona horaria de la oficina: con eso se resuelve la deducción de un viaje.</summary>
    Task<StandardRateBook> BookAsync(Guid tenantId, CancellationToken ct);
    Task<IReadOnlyList<StandardMileageRate>> AllAsync(CancellationToken ct);

    /// <summary>Para cambiarla.</summary>
    Task<StandardMileageRate?> FindAsync(Guid id, CancellationToken ct);
    void Add(StandardMileageRate rate);
}
