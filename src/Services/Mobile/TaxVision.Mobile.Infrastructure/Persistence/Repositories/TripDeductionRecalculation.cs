using BuildingBlocks.TenantTimeZones;
using Microsoft.EntityFrameworkCore;
using TaxVision.Mobile.Application.Platform.MileageRates;
using TaxVision.Mobile.Application.Trips.Abstractions;
using TaxVision.Mobile.Domain.Trips;

namespace TaxVision.Mobile.Infrastructure.Persistence.Repositories;

/// <summary>
/// Recorre por páginas los viajes cerrados con tasa fijada. Cruza oficinas a propósito: la tasa del IRS es una sola. Solo
/// trae fecha, distancia e importe, nunca coordenadas ni clientes.
/// </summary>
public sealed class TripDeductionRecalculation(
    MobileDbContext db,
    IStandardMileageRates rates,
    ITenantTimeZoneResolver zones
) : ITripDeductionRecalculation
{
    private const int PageSize = 2000;

    public async Task<IReadOnlyList<OutdatedDeduction>> FindAsync(
        string purpose,
        int year,
        int take,
        CancellationToken ct
    )
    {
        var catalog = await rates.AllAsync(ct);
        var books = new Dictionary<Guid, StandardRateBook>();
        var found = new List<OutdatedDeduction>();
        var last = Guid.Empty;
        while (true)
        {
            var page = await PageAsync(purpose, year, last, ct);
            foreach (var trip in page)
            {
                if (!books.TryGetValue(trip.TenantId, out var book))
                    books[trip.TenantId] = book = new(catalog, (await zones.ResolveAsync(trip.TenantId, ct)).Zone);
                if (Outdated(trip, purpose, year, book) is not { } outdated)
                    continue;
                found.Add(outdated);
                if (found.Count >= take)
                    return found;
            }
            if (page.Count < PageSize)
                return found;
            last = page[^1].Id;
        }
    }

    // Sin filtro global: los ids salen de la búsqueda anterior.
    public async Task<IReadOnlyDictionary<Guid, Trip>> LoadAsync(IReadOnlyList<Guid> tripIds, CancellationToken ct) =>
        await db.Trips.IgnoreQueryFilters().Where(t => tripIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);

    private sealed record PinnedTrip(
        Guid Id,
        Guid TenantId,
        DateTime StartedAtUtc,
        double DistanceMeters,
        Guid? RateId,
        decimal? Amount
    );

    private Task<List<PinnedTrip>> PageAsync(string purpose, int year, Guid after, CancellationToken ct)
    {
        // Un día de margen a cada lado: el año lo decide la fecha local de cada oficina.
        var from = new DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(-1);
        var to = new DateTime(year + 1, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(1);
        return db
            .Trips.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(t =>
                t.Purpose == purpose
                && t.Status == TripStatus.Completed
                && t.DeletedAtUtc == null
                && t.DeductionRateId != null
                && t.StartedAtUtc >= from
                && t.StartedAtUtc < to
                && t.Id > after
            )
            .OrderBy(t => t.Id)
            .Take(PageSize)
            .Select(t => new PinnedTrip(
                t.Id,
                t.TenantId,
                t.StartedAtUtc,
                t.DistanceMeters,
                t.DeductionRateId,
                t.DeductionAmount
            ))
            .ToListAsync(ct);
    }

    private static OutdatedDeduction? Outdated(PinnedTrip trip, string purpose, int year, StandardRateBook book)
    {
        var date = book.LocalDate(trip.StartedAtUtc);
        if (date.Year != year)
            return null;
        var current = book.InForce(purpose, date);
        if (current?.Id == trip.RateId)
            return null;
        var after = current is null ? 0m : MileageAmount.For(trip.DistanceMeters, current.RatePerMile);
        return new(trip.Id, trip.TenantId, current, trip.Amount ?? 0m, after);
    }
}
