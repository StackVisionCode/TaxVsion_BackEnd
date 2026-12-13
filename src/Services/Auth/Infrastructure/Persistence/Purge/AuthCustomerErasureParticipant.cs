using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Infrastructure.Persistence.Purge;

/// <summary>
/// PB-07: "Delete client" en Auth. Las cuentas de portal del cliente quedan anonimizadas y retiradas (sin poder volver
/// a entrar); sus sesiones se cortan (denylist y aviso) y se borran con los tokens de refresco, los factores MFA, los
/// códigos de recuperación, los dispositivos de confianza, los enlaces pendientes y las invitaciones del cliente. La
/// auditoría de seguridad se conserva sin IP, navegador ni detalle.
/// </summary>
public sealed class AuthCustomerErasureParticipant(
    AuthDbContext db,
    IAccessTokenDenylist denylist,
    ISessionRevocationPublisher revocations
) : ICustomerErasureParticipant
{
    public const string CutoffReason = "customer_erased";

    /// <summary>Lo que se conserva: la auditoría de seguridad, sin datos personales.</summary>
    public const string SecurityAudit = "SecurityAudit";

    public string Service => AuthTenantPurgeParticipant.ServiceName;

    public async Task<CustomerErasureOutcome> EraseAsync(Guid tenantId, Guid customerId, CancellationToken ct)
    {
        if (tenantId == PlatformTenant.Id || tenantId == Guid.Empty || customerId == Guid.Empty)
            return new CustomerErasureOutcome(0, 0);

        var users = await db
            .Users.IgnoreQueryFilters()
            .Where(u =>
                u.TenantId == tenantId && u.CustomerId == customerId && u.ActorType == UserActorType.CustomerPortal
            )
            .ToListAsync(ct);
        var userIds = users.Select(u => u.Id).ToList();
        // Antes de anonimizar: con estos correos se encuentran las líneas de auditoría sin usuario.
        var emails = users
            .Where(u => u.DeactivationReason != UserDeactivationReason.CustomerErased)
            .Select(u => u.Email.Value)
            .ToList();

        // Primero se cierra la puerta (denylist) y después se avisa, igual que SessionAccessCutoff.
        var open = await db
            .UserSessions.IgnoreQueryFilters()
            .Where(s => s.TenantId == tenantId && userIds.Contains(s.UserId) && s.RevokedAtUtc == null)
            .ToListAsync(ct);
        foreach (var session in open)
            await denylist.DenySessionAsync(session.Id, SessionAccessCutoff.DenylistTtl, ct);
        foreach (var session in open)
            await revocations.PublishRevokedAsync(session.TenantId, session.UserId, session.Id, CutoffReason, ct);

        long deleted = 0;
        deleted += await db
            .RefreshTokens.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId && userIds.Contains(x.UserId))
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .UserSessions.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId && userIds.Contains(x.UserId))
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .MfaChallenges.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId && userIds.Contains(x.UserId))
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .MfaMethods.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId && userIds.Contains(x.UserId))
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .RecoveryCodes.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId && userIds.Contains(x.UserId))
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .TrustedDevices.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId && userIds.Contains(x.UserId))
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .PasswordResetTokens.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId && userIds.Contains(x.UserId))
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .EmailVerificationTokens.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId && userIds.Contains(x.UserId))
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .PhoneVerificationTokens.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId && userIds.Contains(x.UserId))
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .Invitations.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId && x.CustomerId == customerId)
            .ExecuteDeleteAsync(ct);

        long anonymized = await db
            .AuthAuditLogs.IgnoreQueryFilters()
            .Where(x =>
                x.TenantId == tenantId
                && (x.IpAddress != null || x.UserAgent != null || x.DetailsJson != null)
                && (
                    (x.UserId != null && userIds.Contains(x.UserId.Value))
                    || (x.TargetId != null && userIds.Contains(x.TargetId.Value))
                    || emails.Any(email => x.DetailsJson!.Contains(email))
                )
            )
            .ExecuteUpdateAsync(
                s =>
                    s.SetProperty(x => x.IpAddress, (string?)null)
                        .SetProperty(x => x.UserAgent, (string?)null)
                        .SetProperty(x => x.DetailsJson, (string?)null),
                ct
            );

        var nowUtc = DateTime.UtcNow;
        foreach (var user in users)
        {
            var erased = user.EraseForDeletedCustomer(nowUtc);
            if (erased.IsFailure || !erased.Value)
                continue;
            anonymized++;
            // Sin IP ni detalle: queda quién y cuándo.
            db.AuthAuditLogs.Add(
                AuthAuditLog.Record(
                    tenantId,
                    null,
                    AuthAuditAction.UserErased,
                    true,
                    null,
                    null,
                    null,
                    targetType: "User",
                    targetId: user.Id
                )
            );
        }

        return new CustomerErasureOutcome(anonymized, deleted, Retained: users.Count > 0 ? [SecurityAudit] : []);
    }
}
