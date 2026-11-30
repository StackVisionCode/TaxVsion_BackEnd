using BuildingBlocks.Common;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Sessions;

namespace TaxVision.Auth.Application.Users.Commands;

/// <summary>
/// Corte de la sesión al renovar sin derecho a la aplicación: revoca con <c>application_access_removed</c>, denylista
/// el <c>sid</c> y deja rastro. Guardar y avisar <c>SessionEnded</c> lo hace el handler.
/// </summary>
public static class ApplicationAccessRemoval
{
    public static async Task EndAsync(
        RefreshToken stored,
        UserSession session,
        ISessionRepository sessions,
        IAccessTokenDenylist denylist,
        IAuthAuditWriter audit,
        IRequestContext request,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        await sessions.RevokeSessionAsync(session.Id, ApplicationAccessErrors.AccessRemovedReason, ct);
        await denylist.DenySessionAsync(session.Id, SessionAccessCutoff.DenylistTtl, ct);
        await audit.AddAsync(
            AuthAuditLog.Record(
                stored.TenantId,
                stored.UserId,
                AuthAuditAction.ApplicationAccessSessionEnded,
                true,
                request.IpAddress,
                request.UserAgent,
                correlation.CorrelationId,
                targetType: "Session",
                targetId: session.Id,
                detailsJson: $$"""{"reason":"{{ApplicationAccessErrors.AccessRemovedReason}}","point":"refresh"}"""
            ),
            ct
        );
    }
}
