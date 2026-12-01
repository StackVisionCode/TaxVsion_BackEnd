using Microsoft.EntityFrameworkCore;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Domain.Sessions;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Infrastructure.Persistence.Repositories;

/// <summary>
/// Lecturas del acceso por aplicación. IgnoreQueryFilters() en todas: la oficina llega explícita (consumidor o
/// pantalla del staff) o la consulta es cross-tenant a propósito (mantenimiento).
/// </summary>
public sealed class ApplicationAccessQueries(AuthDbContext db) : IApplicationAccessQueries
{
    public async Task<IReadOnlyList<UserSession>> GetActiveSessionsAsync(
        Guid tenantId,
        ApplicationSessionScope scope,
        CancellationToken ct = default
    ) => await Active(tenantId, scope).ToListAsync(ct);

    public Task<int> CountActiveSessionsAsync(
        Guid tenantId,
        ApplicationSessionScope scope,
        CancellationToken ct = default
    ) => Active(tenantId, scope).CountAsync(ct);

    public Task<int> CountActivePortalAccountsAsync(Guid tenantId, CancellationToken ct = default) =>
        db
            .Users.IgnoreQueryFilters()
            .CountAsync(
                user => user.TenantId == tenantId && user.ActorType == UserActorType.CustomerPortal && user.IsActive,
                ct
            );

    public Task<int> CountPendingPortalInvitationsAsync(Guid tenantId, CancellationToken ct = default) =>
        db
            .Invitations.IgnoreQueryFilters()
            .CountAsync(
                invitation =>
                    invitation.TenantId == tenantId
                    && invitation.ActorType == UserActorType.CustomerPortal
                    && invitation.Status == Domain.Invitations.InvitationStatus.Pending
                    && invitation.ExpiresAtUtc > DateTime.UtcNow,
                ct
            );

    public async Task<IReadOnlyList<Guid>> FindTenantsWithExpiredMobileGraceAsync(
        DateTime lostBeforeUtc,
        int take,
        CancellationToken ct = default
    ) =>
        await db
            .TenantPlanLimits.IgnoreQueryFilters()
            .Where(limits =>
                limits.ClientMobileAccess == false
                && limits.ClientMobileAccessLostAtUtc != null
                && limits.ClientMobileAccessLostAtUtc <= lostBeforeUtc
                && db.UserSessions.IgnoreQueryFilters()
                    .Any(session =>
                        session.TenantId == limits.Id
                        && session.RevokedAtUtc == null
                        && session.Channel == SessionChannel.Mobile
                        && db.Users.IgnoreQueryFilters()
                            .Any(user => user.Id == session.UserId && user.ActorType == UserActorType.CustomerPortal)
                    )
            )
            .Select(limits => limits.Id)
            .Take(take)
            .ToListAsync(ct);

    private IQueryable<UserSession> Active(Guid tenantId, ApplicationSessionScope scope)
    {
        var actors = scope.Actors.ToList();
        return db
            .UserSessions.IgnoreQueryFilters()
            .Where(session =>
                session.TenantId == tenantId
                && session.RevokedAtUtc == null
                && session.Channel == scope.Channel
                && db.Users.IgnoreQueryFilters()
                    .Any(user => user.Id == session.UserId && actors.Contains(user.ActorType))
            );
    }
}
