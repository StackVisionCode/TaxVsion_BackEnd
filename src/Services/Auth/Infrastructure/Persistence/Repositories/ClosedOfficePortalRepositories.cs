using Microsoft.EntityFrameworkCore;
using TaxVision.Auth.Application.Tenants.ClosedOfficePortal;
using TaxVision.Auth.Domain.Tenants;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Infrastructure.Persistence.Repositories;

public sealed class ClosedOfficePortalPolicyRepository(AuthDbContext db) : IClosedOfficePortalPolicyRepository
{
    public Task<ClosedOfficePortalPolicy?> GetAsync(CancellationToken ct = default) =>
        db.ClosedOfficePortalPolicies.FirstOrDefaultAsync(policy => policy.Id == ClosedOfficePortalPolicy.GlobalId, ct);

    public async Task AddAsync(ClosedOfficePortalPolicy policy, CancellationToken ct = default) =>
        await db.ClosedOfficePortalPolicies.AddAsync(policy, ct);
}

/// <summary>
/// CP-09 (D-91): clientes activos del portal de una oficina. Filtra por la oficina a mano: el consumer del cierre
/// corre con el tenant del evento, no con el de la oficina cerrada.
/// </summary>
public sealed class ClosedOfficePortalClients(AuthDbContext db) : IClosedOfficePortalClients
{
    public async Task<IReadOnlyList<ClosedOfficePortalClient>> ListActiveAsync(
        Guid tenantId,
        CancellationToken ct = default
    )
    {
        var rows = await db
            .Users.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(user => user.TenantId == tenantId && user.ActorType == UserActorType.CustomerPortal && user.IsActive)
            .Select(user => new
            {
                user.Id,
                user.Email,
                user.Name,
            })
            .ToListAsync(ct);
        return [.. rows.Select(row => new ClosedOfficePortalClient(row.Id, row.Email.Value, row.Name))];
    }
}
