using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.Roles;

namespace TaxVision.Auth.Infrastructure.Persistence.Repositories;

/// <summary>Titulares del rol Platform Owner. Tenant fijo: el de plataforma.</summary>
public sealed class PlatformOwners(AuthDbContext db) : IPlatformOwners
{
    public Task<bool> IsOwnerAsync(Guid userId, CancellationToken ct) =>
        OwnerLinks().AnyAsync(link => link.UserId == userId, ct);

    public Task<int> CountActiveAsync(CancellationToken ct) => ActiveOwnerIds().CountAsync(ct);

    public async Task<IReadOnlyList<Guid>> GetActiveIdsAsync(CancellationToken ct) =>
        await ActiveOwnerIds().ToListAsync(ct);

    private IQueryable<UserRole> OwnerLinks() =>
        db.UserRoles.Where(link =>
            db.Roles.IgnoreQueryFilters()
                .Any(role =>
                    role.Id == link.RoleId
                    && role.TenantId == PlatformTenant.Id
                    && role.IsSystem
                    && role.Name == Role.SystemPlatformOwner
                )
        );

    private IQueryable<Guid> ActiveOwnerIds() =>
        OwnerLinks()
            .Join(
                db.Users.IgnoreQueryFilters().Where(user => user.TenantId == PlatformTenant.Id && user.IsActive),
                link => link.UserId,
                user => user.Id,
                (link, user) => user.Id
            )
            .Distinct();
}
