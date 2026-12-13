using BuildingBlocks.Common;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Sessions;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Sessions;
using Wolverine;

namespace TaxVision.Auth.Application.Users.Commands;

/// <summary>Fase 18 — ResolvedTenantId viene del Host de la request (IResolvedTenantContext, poblado
/// por TenantHostResolutionMiddleware), nunca del cliente: el controller lo inyecta, nunca se hace
/// bind directo del body. Null cuando el Host no resolvió a ningún tenant (ej. dev sin subdominio) —
/// en ese caso el binding check se salta, no se puede validar contra un candidato inexistente.
/// <see cref="Surface"/>: cada endpoint de refresh solo rota tokens de su propia cadena.</summary>
public sealed record RefreshAccessTokenCommand(
    string RefreshToken,
    Guid? ResolvedTenantId = null,
    SessionSurface Surface = SessionSurface.Workspace
);

public static class RefreshAccessTokenHandler
{
    public static async Task<Result<AuthTokensResponse>> Handle(
        RefreshAccessTokenCommand command,
        ISessionRepository sessions,
        ISecureTokenService tokens,
        IUserRepository users,
        ITenantRegistry tenants,
        IRoleRepository roles,
        IAuthSessionIssuer issuer,
        ISessionLifetimeGate lifetime,
        IAccessTokenDenylist denylist,
        IAuthAuditWriter audit,
        IRequestContext request,
        ICorrelationContext correlation,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ApplicationAccessGate applicationAccess,
        CancellationToken ct
    )
    {
        var invalid = new Error("Auth.InvalidRefreshToken", "Refresh token is invalid or expired.");

        if (string.IsNullOrWhiteSpace(command.RefreshToken))
            return Result.Failure<AuthTokensResponse>(invalid);

        var stored = await sessions.GetTokenByHashAsync(tokens.Hash(command.RefreshToken), ct);
        if (stored is null || stored.SessionId is null)
            return Result.Failure<AuthTokensResponse>(invalid);

        // Token de otra superficie (web en la ruta móvil o al revés): solo deja rastro. No se revoca nada, para
        // que un error de configuración de la app no cierre sesiones.
        if (stored.Surface != command.Surface)
        {
            await audit.AddAsync(
                AuthAuditLog.Record(
                    stored.TenantId,
                    stored.UserId,
                    AuthAuditAction.RefreshTokenSurfaceMismatch,
                    false,
                    request.IpAddress,
                    request.UserAgent,
                    correlation.CorrelationId,
                    targetType: "Session",
                    targetId: stored.SessionId,
                    detailsJson: $$"""{"tokenSurface":"{{stored.Surface}}","route":"{{command.Surface}}"}"""
                ),
                ct
            );
            await unitOfWork.SaveChangesAsync(ct);
            return Result.Failure<AuthTokensResponse>(invalid);
        }

        // Fase 18 — binding de host: un refresh token emitido para tenantA no debe poder canjearse
        // desde el subdominio de tenantB. Solo se puede validar cuando el Host sí resolvió a un
        // tenant candidato; si no resolvió (null), no hay nada contra qué comparar.
        if (command.ResolvedTenantId is { } resolvedTenantId && resolvedTenantId != stored.TenantId)
        {
            if (await IsSessionRevokedAsync(sessions, stored.SessionId.Value, ct))
                return Result.Failure<AuthTokensResponse>(invalid);

            await sessions.RevokeSessionAsync(stored.SessionId.Value, "refresh_token_host_mismatch", ct);
            await denylist.DenySessionAsync(stored.SessionId.Value, TimeSpan.FromMinutes(20), ct);
            await audit.AddAsync(
                AuthAuditLog.Record(
                    stored.TenantId,
                    stored.UserId,
                    AuthAuditAction.RefreshTokenHostMismatch,
                    false,
                    request.IpAddress,
                    request.UserAgent,
                    correlation.CorrelationId,
                    targetType: "Session",
                    targetId: stored.SessionId
                ),
                ct
            );
            await unitOfWork.SaveChangesAsync(ct);
            await bus.PublishAsync(
                new SecurityAlertIntegrationEvent
                {
                    TenantId = stored.TenantId,
                    UserId = stored.UserId,
                    AlertType = SecurityAlertType.RefreshTokenHostMismatch,
                    IpAddress = request.IpAddress,
                    UserAgent = request.UserAgent,
                    CorrelationId = correlation.CorrelationId,
                }
            );
            await bus.PublishAsync(
                SessionEndedEvents.ForToken(
                    stored,
                    "refresh_token_host_mismatch",
                    DateTime.UtcNow,
                    correlation.CorrelationId
                )
            );
            return Result.Failure<AuthTokensResponse>(invalid);
        }

        var session = await sessions.GetSessionByIdAsync(stored.SessionId.Value, ct);
        // Recarga de página o dos pestañas: el mismo navegador repite el token recién rotado y sigue como si nada.
        var repeated = session?.IsHarmlessRepeat(stored, request.IpAddress, request.UserAgent, DateTime.UtcNow) == true;

        // Detección de reutilización: un token ya rotado/revocado que vuelve a
        // presentarse se trata como robo — se revoca la sesión completa.
        if (!stored.IsActive && !repeated)
        {
            // Sesión ya cortada (cambio de contraseña, la oficina…): se rechaza diciendo por qué, sin re-auditar.
            if (session?.RevokedAtUtc is not null)
                return Result.Failure<AuthTokensResponse>(RefreshRejection.For(session, invalid));

            // Una sesión ya revocada no vuelve a auditar ni a alertar: un cliente en bucle llenaría los avisos.
            if (stored.RevokedAtUtc is not null)
            {
                await sessions.RevokeSessionAsync(stored.SessionId.Value, "token_reuse", ct);
                await denylist.DenySessionAsync(stored.SessionId.Value, TimeSpan.FromMinutes(20), ct);
                await audit.AddAsync(
                    AuthAuditLog.Record(
                        stored.TenantId,
                        stored.UserId,
                        AuthAuditAction.TokenReuseDetected,
                        false,
                        request.IpAddress,
                        request.UserAgent,
                        correlation.CorrelationId,
                        targetType: "Session",
                        targetId: stored.SessionId
                    ),
                    ct
                );
                await unitOfWork.SaveChangesAsync(ct);
                await bus.PublishAsync(
                    new SecurityAlertIntegrationEvent
                    {
                        TenantId = stored.TenantId,
                        UserId = stored.UserId,
                        AlertType = SecurityAlertType.TokenReuseDetected,
                        IpAddress = request.IpAddress,
                        UserAgent = request.UserAgent,
                        CorrelationId = correlation.CorrelationId,
                    }
                );
                await bus.PublishAsync(
                    SessionEndedEvents.ForToken(stored, "token_reuse", DateTime.UtcNow, correlation.CorrelationId)
                );
            }

            return Result.Failure<AuthTokensResponse>(invalid);
        }

        if (session is null || !session.IsActive)
            return Result.Failure<AuthTokensResponse>(RefreshRejection.For(session, invalid));

        // Política de la plataforma: sin actividad (el front deja de renovar) o pasado el máximo, la sesión se corta
        // aquí aunque el navegador siga intentando. Es la defensa del servidor; el aviso del front es solo la UX.
        if (await lifetime.EndReasonAsync(session, ct) is { } endReason)
        {
            await sessions.RevokeSessionAsync(session.Id, endReason, ct);
            await denylist.DenySessionAsync(session.Id, TimeSpan.FromMinutes(20), ct);
            await audit.AddAsync(
                AuthAuditLog.Record(
                    stored.TenantId,
                    stored.UserId,
                    AuthAuditAction.SessionEndedByPolicy,
                    true,
                    request.IpAddress,
                    request.UserAgent,
                    correlation.CorrelationId,
                    targetType: "Session",
                    targetId: session.Id,
                    detailsJson: $$"""{"reason":"{{endReason}}"}"""
                ),
                ct
            );
            await unitOfWork.SaveChangesAsync(ct);
            await bus.PublishAsync(
                SessionEndedEvents.ForToken(stored, endReason, DateTime.UtcNow, correlation.CorrelationId)
            );
            return Result.Failure<AuthTokensResponse>(
                new Error("Auth.SessionExpired", "Your session ended. Please sign in again.")
            );
        }

        // V2-F9-L03: la app de soporte se retiró; su cadena muere como un token inválido.
        var user = await users.GetByIdAsync(stored.UserId, ct);
        if (user is null || !user.IsActive || MobileSurfacePolicy.IsRetired(stored.Surface))
            return Result.Failure<AuthTokensResponse>(invalid);

        // V2-F5-L12: una oficina cerrada solo renueva a su TenantAdmin mientras dure la ventana; al vencer, nadie.
        var tenant = await tenants.GetByIdAsync(user.TenantId, ct);
        if (!applicationAccess.ExportWindow.Admits(tenant, user, stored.Surface))
        {
            return Result.Failure<AuthTokensResponse>(new Error("Tenant.Inactive", "Tenant is inactive."));
        }

        // Fase 2 — backstop de refresh: aunque RevokeAllForTenant corta las sesiones vivas al bloquear,
        // se re-chequea acá para que un refresh en curso no reviva el acceso de empleados/clientes.
        if (BillingAccessPolicy.IsBlockedForBilling(tenant, user.ActorType))
        {
            return Result.Failure<AuthTokensResponse>(
                new Error(
                    "Auth.SubscriptionInactive",
                    "This office's subscription is inactive. Please renew to restore access."
                )
            );
        }

        // Inv. 05: cada rotación mira el derecho a la aplicación; sin él se corta la sesión con su motivo.
        if (
            tenant!.IsActive
            && await applicationAccess.CheckAsync(user, stored.Surface, "refresh", ct) is { } notIncluded
        )
        {
            await ApplicationAccessRemoval.EndAsync(
                stored,
                session,
                sessions,
                denylist,
                audit,
                request,
                correlation,
                ct
            );
            await unitOfWork.SaveChangesAsync(ct);
            await bus.PublishAsync(
                SessionEndedEvents.ForToken(
                    stored,
                    ApplicationAccessErrors.AccessRemovedReason,
                    DateTime.UtcNow,
                    correlation.CorrelationId
                )
            );
            return Result.Failure<AuthTokensResponse>(notIncluded);
        }

        var (roleNames, _) = await UserAccessResolver.ResolveAsync(user, roles, ct);
        var timeZone = UserAccessResolver.EffectiveTimeZone(user, tenant);

        var issued = await issuer.RotateAsync(stored, session, user, timeZone, roleNames, ["refresh"], ct);
        session.Touch(request.IpAddress);

        await audit.AddAsync(
            AuthAuditLog.Record(
                user.TenantId,
                user.Id,
                AuthAuditAction.TokenRefreshed,
                true,
                request.IpAddress,
                request.UserAgent,
                correlation.CorrelationId,
                targetType: "Session",
                targetId: session.Id,
                detailsJson: repeated ? """{"repeated":true}""" : null
            ),
            ct
        );
        await unitOfWork.SaveChangesAsync(ct);

        return Result.Success(
            new AuthTokensResponse(issued.AccessToken, issued.RefreshToken, issued.ExpiresInSeconds)
            {
                SessionExpiresAtUtc = stored.Surface.IsApp()
                    ? PlatformSessionPolicy.MobileSessionExpiresAtUtc(session.CreatedAtUtc)
                    : null,
            }
        );
    }

    private static async Task<bool> IsSessionRevokedAsync(
        ISessionRepository sessions,
        Guid sessionId,
        CancellationToken ct
    ) => (await sessions.GetSessionByIdAsync(sessionId, ct))?.RevokedAtUtc is not null;
}

/// <summary>
/// Motivo del refresh rechazado para el aviso del cliente (CRM, portal y app, IA-M01): solo los que el usuario
/// entiende. <c>account_secured</c> y el resto van sin motivo para no delatar una cuenta asegurada.
/// </summary>
public static class RefreshRejection
{
    private static readonly HashSet<string> Explained = new(StringComparer.Ordinal)
    {
        "password_change",
        "admin_revoke",
        "mfa_reset_by_office",
        "credential_change_required",
        ApplicationAccessErrors.AccessRemovedReason,
    };

    public static Error For(UserSession? session, Error invalid) =>
        session?.RevokedReason is { } reason && Explained.Contains(reason) ? invalid with { Reason = reason } : invalid;
}

public sealed record RevokeRefreshTokenCommand(string RefreshToken);

public static class RevokeRefreshTokenHandler
{
    public static async Task<Result> Handle(
        RevokeRefreshTokenCommand command,
        ISessionRepository sessions,
        ISecureTokenService tokens,
        IAccessTokenDenylist denylist,
        IAuthAuditWriter audit,
        IRequestContext request,
        ICorrelationContext correlation,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        if (string.IsNullOrWhiteSpace(command.RefreshToken))
            return Result.Success();

        var stored = await sessions.GetTokenByHashAsync(tokens.Hash(command.RefreshToken), ct);
        if (stored is null)
            return Result.Success();

        if (stored.SessionId is Guid sessionId)
        {
            await sessions.RevokeSessionAsync(sessionId, "user_logout", ct);
            await denylist.DenySessionAsync(sessionId, TimeSpan.FromMinutes(20), ct);
            await audit.AddAsync(
                AuthAuditLog.Record(
                    stored.TenantId,
                    stored.UserId,
                    AuthAuditAction.SessionRevoked,
                    true,
                    request.IpAddress,
                    request.UserAgent,
                    correlation.CorrelationId,
                    targetType: "Session",
                    targetId: sessionId
                ),
                ct
            );
        }
        else
        {
            stored.Revoke("user_logout");
        }

        await unitOfWork.SaveChangesAsync(ct);
        if (stored.SessionId is not null)
            await bus.PublishAsync(
                SessionEndedEvents.ForToken(stored, "user_logout", DateTime.UtcNow, correlation.CorrelationId)
            );
        return Result.Success();
    }
}
