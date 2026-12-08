using BuildingBlocks.TenantTimeZones;
using Microsoft.EntityFrameworkCore;
using TaxVision.Mobile.Application.Trips.Abstractions;
using TaxVision.Mobile.Domain.Trips;

namespace TaxVision.Mobile.Infrastructure.Persistence.Repositories;

public sealed class StandardMileageRates(MobileDbContext db, ITenantTimeZoneResolver zones) : IStandardMileageRates
{
    public async Task<StandardRateBook> BookAsync(Guid tenantId, CancellationToken ct) =>
        new(await AllAsync(ct), (await zones.ResolveAsync(tenantId, ct)).Zone);

    public async Task<IReadOnlyList<StandardMileageRate>> AllAsync(CancellationToken ct) =>
        await db.StandardMileageRates.AsNoTracking().ToListAsync(ct);

    public async Task<IReadOnlyList<StandardMileageRate>> FindAsync(IReadOnlyList<Guid> ids, CancellationToken ct) =>
        await db.StandardMileageRates.Where(r => ids.Contains(r.Id)).OrderBy(r => r.Purpose).ToListAsync(ct);

    public void Add(StandardMileageRate rate) => db.StandardMileageRates.Add(rate);
}
