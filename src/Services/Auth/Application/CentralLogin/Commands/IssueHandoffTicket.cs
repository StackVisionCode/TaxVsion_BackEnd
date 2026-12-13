using BuildingBlocks.Common;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using BuildingBlocks.Security;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Application.CentralLogin.Commands;

/// <summary><see cref="AccountKind"/> desambigua cuando la persona tiene cuenta Staff y Portal en la misma
/// oficina; sin indicarlo se toma la Staff.</summary>
/// <param name="RememberDevice">
/// El usuario pidió no volver a pedir el código en este navegador. Solo se honra si la oficina
/// REALMENTE retó y el código fue TOTP: un código de recuperación es de un solo uso y de
/// emergencia, así que no deja el equipo marcado (mismo criterio que el login clásico).
/// </param>
public sealed record IssueHandoffTicketCommand(
    Guid DiscoverySessionRef,
    Guid ChosenTenantId,
    string? MfaCode = null,
    UserAccountKind? AccountKind = null,
    bool RememberDevice = false
);

/// <summary>
/// Subdominio destino + vale, para que el frontend arme la URL de <c>continue</c>. <see cref="DeviceToken"/>:
/// el dispositivo de confianza recién marcado, para que lo guarde el origen del login central (el que
/// lo reenvía en el próximo <c>discover-login</c>); null si no se pidió.
/// </summary>
public sealed record HandoffTicketView(string Subdomain, Guid Ticket, string? DeviceToken = null);

/// <summary>
/// Paso 2 del login central (solo cuando hubo selector o MFA): valida que la oficina elegida está en
/// el set ya autenticado, resuelve el MFA si la oficina lo exige, y emite el vale de handoff. El
/// password NO se re-verifica: ya quedó probado en <c>discover-login</c> y guardado en la sesión.
/// MFA soportado: TOTP y recovery codes (stateless). Email/SMS OTP requiere enviar el código en
/// discover — pendiente.
/// </summary>
public static class IssueHandoffTicketHandler
{
    public static async Task<Result<HandoffTicketView>> Handle(
        IssueHandoffTicketCommand command,
        IDiscoverySessionStore sessions,
        IHandoffTicketStore tickets,
        ITenantRegistry tenants,
        IUserRepository users,
        IMfaRepository mfa,
        ITotpService totp,
        ISecretProtector protector,
        ISecureTokenService tokens,
        IAuthAuditWriter audit,
        IRequestContext request,
        ICorrelationContext correlation,
        IUnitOfWork unitOfWork,
        ApplicationAccessGate applicationAccess,
        CancellationToken ct
    )
    {
        var invalid = new Error("Auth.HandoffInvalid", "The sign-in session is invalid or has expired.");

        // Peek, no consume: si el MFA falla, el usuario reintenta dentro de la ventana.
        var session = await sessions.PeekAsync(command.DiscoverySessionRef, ct);
        if (session is null)
            return Result.Failure<HandoffTicketView>(invalid);

        // La oficina elegida tiene que ser una de las que el password ya validó.
        var office = session
            .Offices.Where(o =>
                o.TenantId == command.ChosenTenantId
                && (command.AccountKind is null || o.AccountKind == command.AccountKind)
            )
            .OrderBy(o => o.AccountKind)
            .FirstOrDefault();
        if (office is null)
            return Result.Failure<HandoffTicketView>(invalid);

        // Inv. 05: una oficina en pausa o sin la aplicación se rechaza antes de pedir el código.
        if (await UnavailableAsync(office, users, applicationAccess, ct) is { } unavailable)
            return Result.Failure<HandoffTicketView>(unavailable);

        // El código tiene tope por cuenta: bloqueada, ni el código correcto pasa hasta que venza.
        var now = DateTime.UtcNow;
        var challenged = office.ChallengeRequired ? await users.GetByIdAsync(office.UserId, ct) : null;
        if (CentralMfaAttempts.Blocked(challenged, now) is { } lockedOut)
            return Result.Failure<HandoffTicketView>(lockedOut);

        // El resultado concreto importa: un código de recuperación NO marca el equipo como de
        // confianza, así que hay que distinguirlo de un TOTP en vez de mirar solo si falló.
        MfaCodeCheck? codeCheck = office.ChallengeRequired
            ? await MfaCodeVerifier.VerifyAsync(office.UserId, command.MfaCode, mfa, totp, protector, tokens, ct)
            : null;

        if (office.ChallengeRequired && codeCheck == MfaCodeCheck.Invalid)
        {
            CentralMfaAttempts.RegisterFailure(challenged, now);
            await audit.AddAsync(
                AuthAuditLog.Record(
                    office.TenantId,
                    office.UserId,
                    AuthAuditAction.MfaFailed,
                    false,
                    request.IpAddress,
                    request.UserAgent,
                    correlation.CorrelationId
                ),
                ct
            );
            await unitOfWork.SaveChangesAsync(ct);
            return Result.Failure<HandoffTicketView>(new Error("Auth.MfaInvalid", "MFA code is invalid or expired."));
        }

        CentralMfaAttempts.RegisterSuccess(challenged);

        var tenant = await tenants.GetByIdAsync(office.TenantId, ct);
        if (
            tenant is null
            || !tenant.IsActive && !await AdmitsForExportAsync(tenant, office, users, applicationAccess, ct)
        )
            return Result.Failure<HandoffTicketView>(invalid);

        // Si retó y pasó, ya tiene método → no debe enrolar. Si no retaba, arrastra el flag de setup.
        var rememberDevice = command.RememberDevice && codeCheck == MfaCodeCheck.Totp;
        // El dispositivo se marca acá, en el origen donde se resolvió el código y desde donde se vuelve a
        // entrar: si naciera solo al canjear, lo guardaría el origen de la oficina y el próximo login
        // central (otro origen) no lo encontraría y volvería a pedir el código.
        var deviceToken = rememberDevice
            ? await TrustedDeviceIssuer.IssueAsync(
                office.TenantId,
                office.UserId,
                mfa,
                tokens,
                audit,
                request,
                correlation,
                ct
            )
            : null;
        var ticket = await tickets.IssueAsync(
            new HandoffTicketPayload(office.TenantId, office.UserId, office.MustEnroll, rememberDevice, deviceToken),
            ct
        );
        await sessions.ConsumeAsync(command.DiscoverySessionRef, ct);

        await audit.AddAsync(
            AuthAuditLog.Record(
                office.TenantId,
                office.UserId,
                AuthAuditAction.LoginSucceeded,
                true,
                request.IpAddress,
                request.UserAgent,
                correlation.CorrelationId,
                detailsJson: """{"stage":"handoff_issued"}"""
            ),
            ct
        );
        await unitOfWork.SaveChangesAsync(ct);

        return Result.Success(new HandoffTicketView(tenant.SubDomain, ticket, deviceToken));
    }

    // V2-F5-L12: oficina cerrada, solo su TenantAdmin (o su cliente del portal, CP-09) dentro de la ventana.
    private static async Task<bool> AdmitsForExportAsync(
        TaxVision.Auth.Domain.Tenants.Tenant tenant,
        DiscoveredOffice office,
        IUserRepository users,
        ApplicationAccessGate applicationAccess,
        CancellationToken ct
    ) =>
        await users.GetByIdAsync(office.UserId, ct) is { } user
        && applicationAccess.ExportWindow.Admits(tenant, user, SessionSurface.Workspace);

    private static async Task<Error?> UnavailableAsync(
        DiscoveredOffice office,
        IUserRepository users,
        ApplicationAccessGate applicationAccess,
        CancellationToken ct
    )
    {
        if (office.Availability == OfficeAvailability.OfficePaused)
            return BillingAccessPolicy.SubscriptionInactive;
        var user = await users.GetByIdAsync(office.UserId, ct);
        return user is null ? null : await applicationAccess.CheckAsync(user, SessionSurface.Workspace, "handoff", ct);
    }
}
