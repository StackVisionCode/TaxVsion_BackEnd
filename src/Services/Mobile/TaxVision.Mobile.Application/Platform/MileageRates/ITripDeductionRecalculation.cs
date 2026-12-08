using TaxVision.Mobile.Domain.Trips;

namespace TaxVision.Mobile.Application.Platform.MileageRates;

/// <summary>Viaje cerrado cuya tasa fijada ya no es la que el catálogo da para su fecha.</summary>
public sealed record OutdatedDeduction(
    Guid TripId,
    Guid TenantId,
    StandardMileageRate? NewRate,
    decimal AmountBefore,
    decimal AmountAfter
);

/// <summary>Busca, entre todas las oficinas, los viajes con la tasa desactualizada de un propósito y un año.</summary>
public interface ITripDeductionRecalculation
{
    Task<IReadOnlyList<OutdatedDeduction>> FindAsync(string purpose, int year, int take, CancellationToken ct);

    /// <summary>Los viajes para cambiarlos.</summary>
    Task<IReadOnlyDictionary<Guid, Trip>> LoadAsync(IReadOnlyList<Guid> tripIds, CancellationToken ct);
}
