using BuildingBlocks.Common;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using BuildingBlocks.Security;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Users.Commands;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.RefreshTokens;
using Wolverine;

namespace TaxVision.Auth.Application.Sessions.Commands;

/// <summary>
/// Confirma el takeover de sesión única: canjea el vale emitido por el login (un solo uso), revoca
/// las sesiones anteriores del mismo canal (web o móvil) y materializa la nueva. El vale ya prueba que el login
/// (password + MFA si tocaba) se resolvió — acá no se re-autentica. <see cref="Surface"/> es dónde se
/// confirma: debe coincidir con la del vale (un takeover del CRM no abre el Account ni al revés).
/// </summary>
public sealed record TakeoverSessionCommand(
    Guid Ticket,
    string? DeviceName = null,
    SessionSurface Surface = SessionSurface.Workspace
);

public static class TakeoverSessionHandler
{
    public static async Task<Result<LoginResponse>> Handle(
        TakeoverSessionCommand command,
        ISessionTakeoverTicketStore takeoverTickets,
        IUserRepository users,
        ITenantRegistry tenants,
        IRoleRepository roles,
        IAuthSessionIssuer issuer,
        ISessionRepository sessions,
        IMfaRepository mfa,
        ISecureTokenService secureTokens,
        IAccessTokenDenylist denylist,
        ISessionRevocationPublisher revocationPublisher,
        IAuthAuditWriter audit,
        IRequestContext request,
        ICorrelationContext correlation,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ApplicationAccessGate applicationAccess,
        CancellationToken ct
    )
    {
        // Vale inválido, expirado o ya usado son indistinguibles a propósito: el mensaje no revela cuál.
        var invalid = new Error("Auth.TakeoverInvalid", "The session takeover request is invalid or has expired.");

        var payload = await takeoverTickets.ConsumeAsync(command.Ticket, ct);
        if (payload is null || payload.Surface != command.Surface)
            return Result.Failure<LoginResponse>(invalid);

        var tenant = await tenants.GetByIdAsync(payload.TenantId, ct);
        if (tenant is null || !tenant.IsActive && !applicationAccess.ExportWindow.IsOpen(tenant))
            return Result.Failure<LoginResponse>(invalid);

        // El vale es confiable, pero el usuario pudo desactivarse o quedar asegurado (I-2) en la ventana.
        var user = await users.GetByIdAsync(payload.UserId, ct);
        if (
            user is null
            || user.TenantId != payload.TenantId
            || !user.IsActive
            || user.EnsurePasswordSignInAllowed().IsFailure
            || !applicationAccess.ExportWindow.Admits(tenant, user, payload.Surface)
        )
            return Result.Failure<LoginResponse>(invalid);

        // V2-F5-L12: oficina cerrada; solo su TenantAdmin dentro de la ventana llega aquí.
        var exportOnly = !tenant.IsActive;

        // Tomar la sesión tampoco abre una oficina sin pagar.
        if (BillingAccessPolicy.IsBlockedForBilling(tenant, user.ActorType))
            return Result.Failure<LoginResponse>(BillingAccessPolicy.SubscriptionInactive);

        // Inv. 05, respaldo: tomar la sesión tampoco abre una aplicación sin derecho.
        if (!exportOnly && await applicationAccess.CheckAsync(user, payload.Surface, "takeover", ct) is { } notIncluded)
            return Result.Failure<LoginResponse>(notIncluded);

        if (
            payload.Surface == SessionSurface.Account
            && AccountSurfacePolicy.Check(user, payload.MustEnrollMfa) is { } denied
        )
            return Result.Failure<LoginResponse>(denied);

        // Sesión única por canal: se revocan las anteriores del mismo canal (la web no cae por la app ni al
        // revés). Denylist cada una (20 min cubre la vida máxima del JWT) y revocar en BD.
        var previous = (await sessions.GetActiveSessionsByUserAsync(user.Id, ct))
            .Where(session => session.CompetesWith(payload.Surface))
            .ToList();
        foreach (var session in previous)
        {
            await denylist.DenySessionAsync(session.Id, TimeSpan.FromMinutes(20), ct);
            await sessions.RevokeSessionAsync(session.Id, "single_session_superseded", ct);
        }

        var issued = await SessionEstablishment.IssueAsync(
            user,
            tenant,
            payload.AuthMethods,
            command.DeviceName ?? payload.DeviceName,
            payload.Surface,
            roles,
            issuer,
            ct
        );

        await audit.AddAsync(
            AuthAuditLog.Record(
                user.TenantId,
                user.Id,
                AuthAuditAction.LoginSucceeded,
                true,
                request.IpAddress,
                request.UserAgent,
                correlation.CorrelationId,
                detailsJson: payload.Surface == SessionSurface.Account
                    ? """{"sessionTakeover":true,"surface":"account"}"""
                    : """{"sessionTakeover":true}"""
            ),
            ct
        );
        // "No volver a pedirme el código" se resolvió antes del interstitial, pero no había sesión donde
        // colgar el dispositivo: el pedido viajó en el vale y se cumple recién acá.
        if (exportOnly)
            await audit.AddAsync(ClosedTenantExportAudit.Login(user, request, correlation), ct);
        var deviceToken = await TrustedDeviceIssuer.IssueIfRequestedAsync(
            payload.RememberDevice,
            user,
            mfa,
            secureTokens,
            audit,
            request,
            correlation,
            ct
        );

        await unitOfWork.SaveChangesAsync(ct);

        // Post-commit: avisar en tiempo real a los dispositivos revocados (best-effort).
        foreach (var session in previous)
            await revocationPublisher.PublishRevokedAsync(
                user.TenantId,
                user.Id,
                session.Id,
                "single_session_superseded",
                ct
            );
        foreach (var session in previous)
            await bus.PublishAsync(
                SessionEndedEvents.ForSession(
                    session,
                    "single_session_superseded",
                    DateTime.UtcNow,
                    correlation.CorrelationId
                )
            );

        return Result.Success(
            LoginResponse.ForTokens(
                // El dispositivo viaja DENTRO de los tokens, que es donde ya lo busca el frontend tras
                // el segundo factor: el takeover no es un caso aparte para quien lo consume.
                new AuthTokensResponse(issued.AccessToken, issued.RefreshToken, issued.ExpiresInSeconds, deviceToken)
                {
                    SessionExpiresAtUtc = MobileExpiry(payload.Surface),
                },
                mfaSetupRequired: payload.MustEnrollMfa
            ) with
            {
                PasswordChangeRequired = PasswordChangeRequirement.Applies(user, payload.Surface),
            }
        );
    }

    // A10: la app recibe cuándo caduca su sesión para avisar antes.
    private static DateTime? MobileExpiry(SessionSurface surface) =>
        surface.IsApp() ? Domain.Sessions.PlatformSessionPolicy.MobileSessionExpiresAtUtc(DateTime.UtcNow) : null;
}
