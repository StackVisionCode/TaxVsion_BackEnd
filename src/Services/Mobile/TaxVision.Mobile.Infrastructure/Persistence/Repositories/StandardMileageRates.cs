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

    public Task<StandardMileageRate?> FindAsync(Guid id, CancellationToken ct) =>
        db.StandardMileageRates.FirstOrDefaultAsync(r => r.Id == id, ct);

    public void Add(StandardMileageRate rate) => db.StandardMileageRates.Add(rate);
}
