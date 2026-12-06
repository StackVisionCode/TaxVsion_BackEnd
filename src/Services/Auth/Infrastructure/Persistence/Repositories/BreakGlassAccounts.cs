using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Infrastructure.Persistence.Repositories;

/// <summary>Cuentas de emergencia y operadores activos. Tenant fijo: el de plataforma.</summary>
public sealed class BreakGlassAccounts(AuthDbContext db) : IBreakGlassAccounts
{
    public async Task<IReadOnlyList<Guid>> GetActiveOperatorIdsAsync(CancellationToken ct) =>
        await Operators().Where(user => user.IsActive).Select(user => user.Id).ToListAsync(ct);

    public async Task<IReadOnlyList<Guid>> GetExpiredActiveAsync(DateTime nowUtc, int take, CancellationToken ct) =>
        await Operators()
            .Where(user => user.IsBreakGlass && user.IsActive && user.BreakGlassExpiresAtUtc <= nowUtc)
            .OrderBy(user => user.BreakGlassExpiresAtUtc)
            .Select(user => user.Id)
            .Take(take)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<Guid>> GetReviewOverdueAsync(DateTime nowUtc, int take, CancellationToken ct)
    {
        var activatedBefore = nowUtc - User.BreakGlassReviewWindow;
        return await Operators()
            .Where(user =>
                user.IsBreakGlass
                && user.BreakGlassReviewedAtUtc == null
                && user.BreakGlassReviewOverdueNotifiedAtUtc == null
                && user.BreakGlassActivatedAtUtc <= activatedBefore
            )
            .OrderBy(user => user.BreakGlassActivatedAtUtc)
            .Select(user => user.Id)
            .Take(take)
            .ToListAsync(ct);
    }

    private IQueryable<User> Operators() =>
        db
            .Users.IgnoreQueryFilters()
            .Where(user => user.TenantId == PlatformTenant.Id && user.ActorType == UserActorType.PlatformAdmin);
}
