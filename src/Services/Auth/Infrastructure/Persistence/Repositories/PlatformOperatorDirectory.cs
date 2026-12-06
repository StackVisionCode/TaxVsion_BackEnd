using BuildingBlocks.Common;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Operators.Queries;
using TaxVision.Auth.Application.Platform.Attestations;
using TaxVision.Auth.Domain.Platform;
using TaxVision.Auth.Domain.Roles;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Infrastructure.Persistence.Repositories;

/// <summary>Lectura directa (CQRS simple): fija el tenant de plataforma aunque el contexto traiga otro.</summary>
public sealed class PlatformOperatorDirectory(AuthDbContext db, IOptions<PlatformAttestationOptions> attestation)
    : IPlatformOperatorDirectory
{
    public async Task<PagedResult<PlatformOperatorResponse>> ListAsync(
        int page,
        int size,
        string? search,
        bool? isActive,
        CancellationToken ct
    )
    {
        var query = Operators();
        if (isActive is not null)
            query = query.Where(user => user.IsActive == isActive);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(user =>
                user.Name.Contains(term) || user.LastName.Contains(term) || ((string)(object)user.Email).Contains(term)
            );
        }

        var total = await query.CountAsync(ct);
        var users = await query
            .OrderBy(user => user.Name)
            .ThenBy(user => user.LastName)
            .ThenBy(user => user.Id)
            .Skip((page - 1) * size)
            .Take(size)
            .ToListAsync(ct);

        return new PagedResult<PlatformOperatorResponse>(await ToResponsesAsync(users, ct), page, size, total);
    }

    public async Task<PlatformOperatorResponse?> GetAsync(Guid userId, CancellationToken ct)
    {
        var user = await Operators().FirstOrDefaultAsync(candidate => candidate.Id == userId, ct);
        return user is null ? null : (await ToResponsesAsync([user], ct))[0];
    }

    private IQueryable<User> Operators() =>
        db.Users.IgnoreQueryFilters().AsNoTracking().Where(user => user.TenantId == PlatformTenant.Id);

    private async Task<IReadOnlyList<PlatformOperatorResponse>> ToResponsesAsync(
        IReadOnlyList<User> users,
        CancellationToken ct
    )
    {
        var ids = users.Select(user => user.Id).ToList();
        // Solo la hora del último acceso: la IP de la sesión no sale de aquí.
        var lastSeen = await db
            .UserSessions.IgnoreQueryFilters()
            .Where(session => session.TenantId == PlatformTenant.Id && ids.Contains(session.UserId))
            .GroupBy(session => session.UserId)
            .Select(group => new { UserId = group.Key, LastSeen = group.Max(session => session.LastSeenAtUtc) })
            .ToDictionaryAsync(row => row.UserId, row => row.LastSeen, ct);
        var roles = await (
            from link in db.UserRoles
            join role in db.Roles.IgnoreQueryFilters() on link.RoleId equals role.Id
            where ids.Contains(link.UserId) && role.TenantId == PlatformTenant.Id
            orderby role.Name
            select new
            {
                link.UserId,
                role.Id,
                role.Name,
                IsOwner = role.IsSystem && role.Name == Role.SystemPlatformOwner,
            }
        ).ToListAsync(ct);
        var attestations = await AttestationStatusesAsync(ids, ct);

        return users
            .Select(user => new PlatformOperatorResponse(
                user.Id,
                user.Name,
                user.LastName,
                user.Email.Value,
                user.IsActive,
                user.Status.ToString(),
                user.MfaEnabled,
                lastSeen.TryGetValue(user.Id, out var seen) ? DateOnly.FromDateTime(seen) : null,
                roles
                    .Where(role => role.UserId == user.Id)
                    .Select(role => new PlatformOperatorRoleResponse(role.Id, role.Name))
                    .ToList(),
                roles.Any(role => role.UserId == user.Id && role.IsOwner),
                user.IsBreakGlass,
                user.BreakGlassExpiresAtUtc,
                user.BreakGlassReviewedAtUtc,
                lastSeen.TryGetValue(user.Id, out var seenAt) ? seenAt : null,
                user.CreatedAtUtc,
                attestations?.GetValueOrDefault(user.Id, OperatorAttestationStatuses.Missing)
            ))
            .ToList();
    }

    /// <summary>
    /// Estado del aviso §7216 como en la lista de firmas: Signed si la última firma es de la versión vigente, Outdated
    /// si es de otra y Missing sin firma. Null con la bandera apagada.
    /// </summary>
    private async Task<Dictionary<Guid, string>?> AttestationStatusesAsync(List<Guid> ids, CancellationToken ct)
    {
        if (!attestation.Value.Enabled)
            return null;

        var current = await db
            .OperatorNoticeVersions.IgnoreQueryFilters()
            .Where(notice => notice.TenantId == PlatformTenant.Id && notice.Status == OperatorNoticeStatus.Published)
            .OrderByDescending(notice => notice.Version)
            .Select(notice => (Guid?)notice.Id)
            .FirstOrDefaultAsync(ct);
        var signatures = await db
            .OperatorAttestations.IgnoreQueryFilters()
            .Where(a => a.TenantId == PlatformTenant.Id && ids.Contains(a.UserId))
            .Select(a => new
            {
                a.UserId,
                a.NoticeVersionId,
                a.NoticeVersion,
            })
            .ToListAsync(ct);

        return signatures
            .GroupBy(a => a.UserId)
            .ToDictionary(
                group => group.Key,
                group =>
                    group.OrderByDescending(a => a.NoticeVersion).First().NoticeVersionId == current
                        ? OperatorAttestationStatuses.Signed
                        : OperatorAttestationStatuses.Outdated
            );
    }
}
