using Microsoft.EntityFrameworkCore;
using TaxVision.Mobile.Application.Access;
using TaxVision.Mobile.Domain.Access;

namespace TaxVision.Mobile.Infrastructure.Persistence.Repositories;

// Con seguimiento para que el consumidor la modifique; tenant siempre explícito.
public sealed class MobileAppAccessRepository(MobileDbContext db) : IMobileAppAccessRepository
{
    public Task<MobileAppAccess?> GetAsync(Guid tenantId, CancellationToken ct) =>
        db.MobileAppAccess.IgnoreQueryFilters().FirstOrDefaultAsync(a => a.TenantId == tenantId, ct);

    public async Task AddAsync(MobileAppAccess access, CancellationToken ct) =>
        await db.MobileAppAccess.AddAsync(access, ct);
}
