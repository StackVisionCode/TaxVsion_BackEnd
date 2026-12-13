using BuildingBlocks.Common;
using Microsoft.EntityFrameworkCore;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.Invitations;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Infrastructure.Persistence.Repositories;

/// <summary>
/// V2-F5-L05: el operador lee desde la oficina de plataforma, así que el filtro ambiental no sirve:
/// <c>IgnoreQueryFilters()</c> y siempre el <c>TenantId</c> explícito de la ruta. Solo personal.
/// </summary>
public sealed class PlatformOfficeMembersReader(AuthDbContext db) : IPlatformOfficeMembersReader
{
    public async Task<IReadOnlyList<PlatformOfficeMemberRow>> ListStaffAsync(
        Guid tenantId,
        int take,
        CancellationToken ct
    )
    {
        var users = await db
            .Users.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(user =>
                user.TenantId == tenantId
                && (user.ActorType == UserActorType.TenantAdmin || user.ActorType == UserActorType.TenantEmployee)
            )
            .OrderBy(user => user.Name)
            .ThenBy(user => user.LastName)
            .Take(take)
            .ToListAsync(ct);
        if (users.Count == 0)
            return [];

        var ids = users.Select(user => user.Id).ToList();
        var lastAccess = await db
            .UserSessions.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(session => session.TenantId == tenantId && ids.Contains(session.UserId))
            .GroupBy(session => session.UserId)
            .Select(group => new { UserId = group.Key, LastSeen = group.Max(session => session.LastSeenAtUtc) })
            .ToDictionaryAsync(row => row.UserId, row => row.LastSeen, ct);
        var roles = await db
            .UserRoles.AsNoTracking()
            .Where(link => ids.Contains(link.UserId))
            .Join(
                // El UserId del vínculo es el límite real (mismo criterio que RoleRepository).
                db.Roles.IgnoreQueryFilters().Where(role => role.IsActive),
                link => link.RoleId,
                role => role.Id,
                (link, role) => new { link.UserId, role.Name }
            )
            .ToListAsync(ct);
        var rolesByUser = roles.ToLookup(row => row.UserId, row => row.Name);

        return users
            .Select(user => new PlatformOfficeMemberRow(
                user,
                lastAccess.TryGetValue(user.Id, out var seen) ? seen : null,
                rolesByUser[user.Id].Distinct(StringComparer.OrdinalIgnoreCase).Order().ToList()
            ))
            .ToList();
    }

    public async Task<IReadOnlyList<User>> FindStaffAsync(IReadOnlyCollection<Guid> userIds, CancellationToken ct)
    {
        var ids = userIds.ToList();
        // IgnoreQueryFilters: nombres del personal de varias oficinas, protegido por permiso.
        return await db
            .Users.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(user =>
                ids.Contains(user.Id)
                && (user.ActorType == UserActorType.TenantAdmin || user.ActorType == UserActorType.TenantEmployee)
            )
            .ToListAsync(ct);
    }

    public async Task<PagedResult<Invitation>> ListStaffInvitationsAsync(
        Guid tenantId,
        InvitationStatus? status,
        int page,
        int size,
        CancellationToken ct
    )
    {
        var query = db
            .Invitations.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(invitation =>
                invitation.TenantId == tenantId
                && (
                    invitation.ActorType == UserActorType.TenantAdmin
                    || invitation.ActorType == UserActorType.TenantEmployee
                )
            );
        if (status is not null)
            query = query.Where(invitation => invitation.Status == status);

        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(invitation => invitation.CreatedAtUtc)
            .Skip((page - 1) * size)
            .Take(size)
            .ToListAsync(ct);
        return new PagedResult<Invitation>(items, page, size, total);
    }
}

/// <summary>V2-F5-L07: sesiones vivas y eventos de seguridad de todas las oficinas o de una (tenant explícito).</summary>
public sealed class PlatformSecurityReader(AuthDbContext db) : IPlatformSecurityReader
{
    public async Task<PagedResult<PlatformSessionRow>> ListActiveSessionsAsync(
        Guid? tenantId,
        Guid? userId,
        int page,
        int size,
        CancellationToken ct
    )
    {
        var query = db.UserSessions.IgnoreQueryFilters().AsNoTracking().Where(session => session.RevokedAtUtc == null);
        if (tenantId is { } tenant)
            query = query.Where(session => session.TenantId == tenant);
        if (userId is { } user)
            query = query.Where(session => session.UserId == user);

        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(session => session.LastSeenAtUtc)
            .Skip((page - 1) * size)
            .Take(size)
            .Select(session => new PlatformSessionRow(
                session.Id,
                session.TenantId,
                session.UserId,
                session.Channel,
                session.DeviceName,
                session.IpAddress,
                session.CreatedAtUtc,
                session.LastSeenAtUtc
            ))
            .ToListAsync(ct);
        return new PagedResult<PlatformSessionRow>(items, page, size, total);
    }

    public async Task<PagedResult<PlatformSecurityEventRow>> ListSecurityEventsAsync(
        Guid? tenantId,
        IReadOnlyCollection<string> actions,
        DateTime fromUtc,
        DateTime toUtc,
        int page,
        int size,
        CancellationToken ct
    )
    {
        var codes = actions.ToList();
        var query = db
            .AuthAuditLogs.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(log => codes.Contains(log.Action) && log.OccurredAtUtc >= fromUtc && log.OccurredAtUtc <= toUtc);
        if (tenantId is { } tenant)
            query = query.Where(log => log.TenantId == tenant);

        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(log => log.OccurredAtUtc)
            .Skip((page - 1) * size)
            .Take(size)
            .Select(log => new PlatformSecurityEventRow(
                log.Id,
                log.TenantId,
                log.UserId,
                log.Action,
                log.Success,
                log.ActorType,
                log.TargetType,
                log.TargetId,
                log.IpAddress,
                log.OccurredAtUtc
            ))
            .ToListAsync(ct);
        return new PagedResult<PlatformSecurityEventRow>(items, page, size, total);
    }
}
