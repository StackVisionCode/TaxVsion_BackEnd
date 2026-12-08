using BuildingBlocks.Common;
using Microsoft.EntityFrameworkCore;
using TaxVision.Mobile.Application.Trips;
using TaxVision.Mobile.Application.Trips.Abstractions;
using TaxVision.Mobile.Domain.Trips;

namespace TaxVision.Mobile.Infrastructure.Persistence.Repositories;

public sealed class TripRepository(MobileDbContext db) : ITripRepository
{
    // Sin filtro global: la oficina y el cliente van explícitos, y vacíos no devuelven nada.
    private IQueryable<Trip> Owned(Guid tenant, Guid customer) =>
        db
            .Trips.IgnoreQueryFilters()
            .Where(x =>
                tenant != Guid.Empty && customer != Guid.Empty && x.TenantId == tenant && x.CustomerId == customer
            );

    public Task<Trip?> FindAsync(Guid tenant, Guid customer, Guid id, CancellationToken ct) =>
        Owned(tenant, customer).SingleOrDefaultAsync(x => x.Id == id, ct);

    public Task<Trip?> FindClientAsync(Guid tenant, Guid customer, Guid id, CancellationToken ct) =>
        Owned(tenant, customer).SingleOrDefaultAsync(x => x.ClientTripId == id, ct);

    public Task<TripOperation?> OperationAsync(
        Guid tenant,
        Guid customer,
        Guid trip,
        long sequence,
        CancellationToken ct
    ) =>
        // Sin filtro global: oficina, cliente y viaje van explícitos.
        db
            .TripOperations.IgnoreQueryFilters()
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.TenantId == tenant && x.CustomerId == customer && x.TripId == trip && x.Sequence == sequence,
                ct
            );

    public void Add(Trip trip) => db.Trips.Add(trip);

    public void AddPoint(TripPoint point) => db.TripPoints.Add(point);

    // Borrado en lote, sin cargar los puntos: corre en la transacción del handler que lo llama.
    // Sin filtro global: oficina, cliente y viaje van explícitos, y vacíos no borran nada.
    public async Task DeletePointsAsync(Guid tenant, Guid customer, Guid trip, CancellationToken ct)
    {
        var points = db
            .TripPoints.IgnoreQueryFilters()
            .Where(x =>
                tenant != Guid.Empty
                && customer != Guid.Empty
                && trip != Guid.Empty
                && x.TenantId == tenant
                && x.CustomerId == customer
                && x.TripId == trip
            );
        if (db.Database.IsRelational())
            await points.ExecuteDeleteAsync(ct);
        else
            // El proveedor en memoria de las pruebas no tiene borrado en lote.
            db.TripPoints.RemoveRange(await points.ToListAsync(ct));
    }

    public void AddOperation(TripOperation operation) => db.TripOperations.Add(operation);

    public void AddDeductionChange(TripDeductionChange change) => db.TripDeductionChanges.Add(change);

    public Task<bool> HasVehicleTripsAsync(Guid tenant, Guid customer, Guid vehicle, CancellationToken ct) =>
        Owned(tenant, customer).AnyAsync(x => x.VehicleId == vehicle, ct);

    public async Task<PagedResult<Trip>> ListAsync(Guid tenant, Guid customer, TripFilter f, CancellationToken ct)
    {
        var query = Owned(tenant, customer).AsNoTracking().Where(x => x.DeletedAtUtc == null);
        if (f.StartDate.HasValue)
        {
            var start = f.StartDate.Value.UtcDateTime;
            query = query.Where(x => x.StartedAtUtc >= start);
        }
        if (f.EndDate.HasValue)
        {
            var end = f.EndDate.Value.UtcDateTime;
            query = query.Where(x => x.StartedAtUtc <= end);
        }
        if (f.Purpose is not null)
            query = query.Where(x => x.Purpose == f.Purpose);
        if (f.Status.HasValue)
            query = query.Where(x => x.Status == f.Status.Value);
        if (f.VehicleId.HasValue)
            query = query.Where(x => x.VehicleId == f.VehicleId.Value);
        if (f.MinDistanceMiles.HasValue)
        {
            var meters = f.MinDistanceMiles.Value * 1609.344;
            query = query.Where(x => x.DistanceMeters >= meters);
        }
        if (f.MaxDistanceMiles.HasValue)
        {
            var meters = f.MaxDistanceMiles.Value * 1609.344;
            query = query.Where(x => x.DistanceMeters <= meters);
        }
        var count = await query.CountAsync(ct);
        var asc = f.SortOrder == "asc";
        IOrderedQueryable<Trip> ordered = f.SortBy switch
        {
            "distance" => asc ? query.OrderBy(x => x.DistanceMeters) : query.OrderByDescending(x => x.DistanceMeters),
            "duration" => asc
                ? query.OrderBy(x => x.ActiveDurationSeconds)
                : query.OrderByDescending(x => x.ActiveDurationSeconds),
            _ => asc ? query.OrderBy(x => x.StartedAtUtc) : query.OrderByDescending(x => x.StartedAtUtc),
        };
        var items = await ordered.ThenBy(x => x.Id).Skip((f.Page - 1) * f.Size).Take(f.Size).ToListAsync(ct);
        return new(items, f.Page, f.Size, count);
    }

    public async Task<IReadOnlyList<Trip>> ActiveAsync(Guid tenant, Guid customer, CancellationToken ct) =>
        await Owned(tenant, customer)
            .AsNoTracking()
            .Where(x => x.DeletedAtUtc == null && (x.Status == TripStatus.InProgress || x.Status == TripStatus.Paused))
            .OrderByDescending(x => x.StartedAtUtc)
            .ThenBy(x => x.Id)
            .Take(100)
            .ToListAsync(ct);

    public async Task<TripPointsPage> PointsAsync(
        Guid tenant,
        Guid customer,
        Guid trip,
        long after,
        int size,
        CancellationToken ct
    )
    {
        // Sin filtro global: oficina, cliente y viaje van explícitos.
        var rows = await db
            .TripPoints.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(x => x.TenantId == tenant && x.CustomerId == customer && x.TripId == trip && x.Sequence > after)
            .OrderBy(x => x.Sequence)
            .Take(size + 1)
            .ToListAsync(ct);
        var items = rows.Take(size).Select(TripPointResponse.From).ToArray();
        return new(items, items.Length > 0 ? items[^1].Sequence : after, rows.Count > size);
    }

    // Sin filtro global: la oficina va explícita.
    public Task<MileageRate?> EffectiveRateAsync(Guid tenant, string purpose, DateOnly date, CancellationToken ct) =>
        db
            .MileageRates.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(x =>
                x.TenantId == tenant && x.Purpose == purpose && x.EffectiveFrom <= date && x.RemovedAtUtc == null
            )
            .OrderByDescending(x => x.EffectiveFrom)
            .FirstOrDefaultAsync(ct);

    // Sin filtro global: la oficina va explícita.
    public Task<MileageRate?> FindRateAsync(Guid tenant, Guid id, CancellationToken ct) =>
        db
            .MileageRates.IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.TenantId == tenant && x.Id == id && x.RemovedAtUtc == null, ct);

    public void AddRate(MileageRate rate) => db.MileageRates.Add(rate);

    public async Task<PagedResult<MileageRate>> RatesAsync(Guid tenant, int page, int size, CancellationToken ct)
    {
        // Sin filtro global: la oficina va explícita.
        var query = db
            .MileageRates.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(x => x.TenantId == tenant && x.RemovedAtUtc == null);
        var count = await query.CountAsync(ct);
        var rows = await query
            .OrderByDescending(x => x.EffectiveFrom)
            .ThenBy(x => x.Id)
            .Skip((page - 1) * size)
            .Take(size)
            .ToListAsync(ct);
        return new(rows, page, size, count);
    }

    // Sin filtro global: la oficina va explícita y una oficina vacía no devuelve nada.
    public Task<MileageRetentionPolicy?> RetentionPolicyAsync(Guid tenant, CancellationToken ct) =>
        db
            .MileageRetentionPolicies.IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => tenant != Guid.Empty && x.TenantId == tenant, ct);

    public void AddRetentionPolicy(MileageRetentionPolicy policy) => db.MileageRetentionPolicies.Add(policy);

    private IQueryable<Trip> Completed(Guid tenant, Guid customer) =>
        Owned(tenant, customer).AsNoTracking().Where(x => x.Status == TripStatus.Completed && x.DeletedAtUtc == null);

    private static DateTime Boundary(DateOnly date, TimeZoneInfo zone)
    {
        var local = date.ToDateTime(TimeOnly.MinValue);
        // Algunas zonas adelantan el reloj a medianoche: usar el primer instante civil valido.
        while (zone.IsInvalidTime(local))
            local = local.AddMinutes(1);
        return TimeZoneInfo.ConvertTimeToUtc(local, zone);
    }

    private static async Task<StatisticsTotals> Totals(IQueryable<Trip> query, CancellationToken ct) =>
        await query
            .GroupBy(_ => 1)
            .Select(g => new StatisticsTotals(
                g.Count(),
                g.Sum(x => x.DistanceMeters) / 1609.344,
                g.Sum(x => x.ActiveDurationSeconds)
            ))
            .SingleOrDefaultAsync(ct)
        ?? new(0, 0, 0);

    public async Task<TripStatisticsResponse> StatisticsAsync(
        Guid tenant,
        Guid customer,
        DateTime nowUtc,
        TimeZoneInfo zone,
        string iana,
        StandardRateBook book,
        CancellationToken ct
    )
    {
        var query = Completed(tenant, customer);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(nowUtc, zone));
        var week = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var weekUtc = Boundary(week, zone);
        var monthUtc = Boundary(new(today.Year, today.Month, 1), zone);
        var yearUtc = Boundary(new(today.Year, 1, 1), zone);
        var all = await Totals(query, ct);
        var w = await Totals(query.Where(x => x.StartedAtUtc >= weekUtc && x.StartedAtUtc <= nowUtc), ct);
        var m = await Totals(query.Where(x => x.StartedAtUtc >= monthUtc && x.StartedAtUtc <= nowUtc), ct);
        var y = await Totals(query.Where(x => x.StartedAtUtc >= yearUtc && x.StartedAtUtc <= nowUtc), ct);
        var purposes = await query
            .GroupBy(x => x.Purpose)
            .Select(g => new PurposeMileage(g.Key, g.Sum(x => x.DistanceMeters) / 1609.344))
            .ToListAsync(ct);
        var deductions = await DeductionsAsync(query, monthUtc, yearUtc, nowUtc, book, ct);
        return new(
            all.Trips,
            all.Miles,
            all.Miles * 1.609344,
            all.Seconds,
            w.Trips,
            w.Miles,
            m.Trips,
            m.Miles,
            y.Trips,
            y.Miles,
            all.Trips > 0 ? all.Miles / all.Trips : 0,
            all.Trips > 0 ? all.Seconds / all.Trips : 0,
            purposes,
            deductions.Any ? [new(StandardMileageRate.UsDollar, deductions.Total)] : [],
            deductions.Missing,
            iana,
            deductions.Month,
            deductions.Year
        );
    }

    private sealed record DeductionTotals(bool Any, decimal Total, decimal Month, decimal Year, int Missing);

    // Lo fijado se suma en SQL; los viajes anteriores a fijar la tasa se resuelven con la de su fecha.
    private static async Task<DeductionTotals> DeductionsAsync(
        IQueryable<Trip> completed,
        DateTime monthUtc,
        DateTime yearUtc,
        DateTime nowUtc,
        StandardRateBook book,
        CancellationToken ct
    )
    {
        var pinned = completed.Where(x => x.DeductionRateId != null);
        var month = pinned.Where(x => x.StartedAtUtc >= monthUtc && x.StartedAtUtc <= nowUtc);
        var year = pinned.Where(x => x.StartedAtUtc >= yearUtc && x.StartedAtUtc <= nowUtc);
        var later = await DeductionsLaterAsync(completed, book, ct);
        decimal Later(DateTime sinceUtc) =>
            later.Where(x => x.At >= sinceUtc && x.At <= nowUtc).Sum(x => x.Deduction.Amount ?? 0m);
        return new(
            later.Any(x => x.Deduction.Amount is not null) || await pinned.AnyAsync(ct),
            await pinned.SumAsync(x => x.DeductionAmount ?? 0m, ct) + later.Sum(x => x.Deduction.Amount ?? 0m),
            await month.SumAsync(x => x.DeductionAmount ?? 0m, ct) + Later(monthUtc),
            await year.SumAsync(x => x.DeductionAmount ?? 0m, ct) + Later(yearUtc),
            later.Count(x => x.Deduction.Status == TripDeductionStatus.RateMissing)
        );
    }

    private static async Task<IReadOnlyList<(DateTime At, TripDeduction Deduction)>> DeductionsLaterAsync(
        IQueryable<Trip> completed,
        StandardRateBook book,
        CancellationToken ct
    )
    {
        var rows = await completed
            .Where(x => x.DeductionRateId == null && x.Purpose != TripPurpose.Personal)
            .Select(x => new
            {
                x.Purpose,
                x.Status,
                x.StartedAtUtc,
                x.DistanceMeters,
            })
            .ToListAsync(ct);
        return rows.Select(x =>
                (
                    x.StartedAtUtc,
                    book.Resolve(new(x.Purpose, x.Status, x.StartedAtUtc, x.DistanceMeters, null, null, null))
                )
            )
            .ToArray();
    }

    public async Task<IReadOnlyList<DailyMileageResponse>> DailyAsync(
        Guid tenant,
        Guid customer,
        DateOnly from,
        DateOnly to,
        TimeZoneInfo zone,
        CancellationToken ct
    )
    {
        var start = Boundary(from, zone);
        var end = Boundary(to.AddDays(1), zone);
        var inRange = Completed(tenant, customer).Where(x => x.StartedAtUtc >= start && x.StartedAtUtc < end);
        var byDate = SqlServerZoneId(zone) is { } windows
            ? await DailyBySqlAsync(inRange, windows, ct)
            : await DailyInMemoryAsync(inRange, zone, ct);
        var result = new List<DailyMileageResponse>();
        for (var date = from; date <= to; date = date.AddDays(1))
            result.Add(byDate.TryGetValue(date, out var row) ? new(date, row.Miles, row.Count) : new(date, 0, 0));
        return result;
    }

    // SQL Server solo entiende ids de Windows en AT TIME ZONE, incluso en Linux. null: la zona no tiene
    // equivalente y el día local se calcula en .NET; a SQL nunca llega un id que no conoce.
    private static string? SqlServerZoneId(TimeZoneInfo zone)
    {
        if (TimeZoneInfo.TryConvertIanaIdToWindowsId(zone.Id, out var windows))
            return windows;
        return TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out _) ? zone.Id : null;
    }

    private static async Task<Dictionary<DateOnly, (double Miles, int Count)>> DailyBySqlAsync(
        IQueryable<Trip> trips,
        string windowsZoneId,
        CancellationToken ct
    )
    {
        var rows = await trips
            .GroupBy(x => EF.Functions.AtTimeZone(EF.Functions.AtTimeZone(x.StartedAtUtc, "UTC"), windowsZoneId).Date)
            .Select(g => new
            {
                Day = g.Key,
                Miles = g.Sum(x => x.DistanceMeters) / 1609.344,
                Count = g.Count(),
            })
            .ToListAsync(ct);
        return rows.ToDictionary(x => DateOnly.FromDateTime(x.Day), x => (x.Miles, x.Count));
    }

    private static async Task<Dictionary<DateOnly, (double Miles, int Count)>> DailyInMemoryAsync(
        IQueryable<Trip> trips,
        TimeZoneInfo zone,
        CancellationToken ct
    )
    {
        var rows = await trips.Select(x => new { x.StartedAtUtc, x.DistanceMeters }).ToListAsync(ct);
        return rows.GroupBy(x => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(x.StartedAtUtc, zone)))
            .ToDictionary(g => g.Key, g => (g.Sum(x => x.DistanceMeters) / 1609.344, g.Count()));
    }
}
