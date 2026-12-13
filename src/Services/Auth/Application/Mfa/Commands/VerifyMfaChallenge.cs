using BuildingBlocks.Common;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using BuildingBlocks.Security;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.CentralLogin;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Users.Commands;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.Mfa;
using TaxVision.Auth.Domain.RefreshTokens;

namespace TaxVision.Auth.Application.Mfa.Commands;

/// <summary>
/// Paso 2 del login: verifica el código TOTP/OTP o un recovery code contra el
/// desafío identificado por el login ticket, y emite la sesión y los tokens.
/// <see cref="Surface"/> la fija el controller, nunca el body: <c>Mobile</c> solo desde la ruta de las apps.
/// </summary>
public sealed record VerifyMfaChallengeCommand(
    string LoginTicket,
    string? Code,
    string? RecoveryCode,
    bool RememberDevice = false,
    string? DeviceName = null,
    SessionSurface Surface = SessionSurface.Workspace
);

/// <summary>
/// Respuesta del paso 2: tokens, o —si el usuario ya tenía una sesión activa— un vale de takeover de
/// sesión única para que el frontend confirme (mismo patrón que <see cref="LoginResponse"/>). Cuando
/// hace falta takeover se difiere el mint, y con él el "recordar dispositivo": el usuario re-verifica
/// el 2.º factor la próxima vez en el dispositivo nuevo.
/// </summary>
public sealed record MfaVerifyResponse(
    AuthTokensResponse? Tokens,
    bool TakeoverRequired = false,
    string? TakeoverTicket = null,
    int? TakeoverTicketExpiresInSeconds = null,
    bool PasswordChangeRequired = false
)
{
    public static MfaVerifyResponse ForTokens(AuthTokensResponse tokens) => new(tokens);

    public static MfaVerifyResponse ForTakeover(string takeoverTicket, int ticketSeconds) =>
        new(
            null,
            TakeoverRequired: true,
            TakeoverTicket: takeoverTicket,
            TakeoverTicketExpiresInSeconds: ticketSeconds
        );
}

public static class VerifyMfaChallengeHandler
{
    public static async Task<Result<MfaVerifyResponse>> Handle(
        VerifyMfaChallengeCommand command,
        IMfaRepository mfa,
        ISecureTokenService tokens,
        IUserRepository users,
        ITenantRegistry tenants,
        IRoleRepository roles,
        ITotpService totp,
        ISecretProtector protector,
        IAuthSessionIssuer issuer,
        ISessionRepository sessions,
        ISessionTakeoverTicketStore takeoverTickets,
        ISessionLifetimeGate lifetime,
        IAuthAuditWriter audit,
        IRequestContext request,
        ICorrelationContext correlation,
        IUnitOfWork unitOfWork,
        ApplicationAccessGate applicationAccess,
        CancellationToken ct
    )
    {
        var invalid = new Error("Auth.MfaInvalid", "MFA code is invalid or expired.");
        var now = DateTime.UtcNow;

        if (string.IsNullOrWhiteSpace(command.LoginTicket))
            return Result.Failure<MfaVerifyResponse>(invalid);

        var challenge = await mfa.GetChallengeByTicketHashAsync(tokens.Hash(command.LoginTicket), ct);
        // Un desafío pedido por otra superficie (web o app) responde igual que uno que no existe.
        if (challenge is null || !challenge.IsUsable(now) || challenge.Surface != command.Surface)
            return Result.Failure<MfaVerifyResponse>(invalid);

        // Sesión de app sin permiso (staff de oficina): mismo error genérico que un código malo.
        // I-2: si la oficina aseguró la cuenta después de la contraseña, el desafío pendiente ya no abre sesión.
        var user = await users.GetByIdAsync(challenge.UserId, ct);
        if (
            user is null
            || !user.IsActive
            || user.EnsurePasswordSignInAllowed().IsFailure
            || !MobileSurfacePolicy.Allows(user, command.Surface)
        )
            return Result.Failure<MfaVerifyResponse>(invalid);

        // Los códigos errados cuentan contra el bloqueo de la cuenta, no solo del desafío.
        if (CentralMfaAttempts.Blocked(user, now) is { } blocked)
            return Result.Failure<MfaVerifyResponse>(blocked);

        var tenant = await tenants.GetByIdAsync(user.TenantId, ct);
        // CP-09 (D-91): de una oficina cerrada solo sigue su cliente del portal dentro del plazo de descarga.
        if (
            tenant is null
            || !tenant.IsActive && !applicationAccess.ExportWindow.IsPortalDownloadOnly(tenant, user, command.Surface)
        )
            return Result.Failure<MfaVerifyResponse>(invalid);

        // La oficina pudo quedar sin pagar entre el login y el código: el MFA no abre lo que el login cerró.
        if (BillingAccessPolicy.IsBlockedForBilling(tenant, user.ActorType))
            return Result.Failure<MfaVerifyResponse>(BillingAccessPolicy.SubscriptionInactive);

        // Inv. 05, respaldo: el derecho a la aplicación pudo cambiar entre la contraseña y el código.
        if (
            tenant.IsActive
            && await applicationAccess.CheckAsync(user, command.Surface, "mfa_verify", ct) is { } notIncluded
        )
            return Result.Failure<MfaVerifyResponse>(notIncluded);

        var verified = false;
        var usedRecoveryCode = false;
        string methodAmr = "otp";

        if (!string.IsNullOrWhiteSpace(command.RecoveryCode))
        {
            var codeHash = tokens.Hash(command.RecoveryCode.Trim());
            var recoveryCodes = await mfa.GetRecoveryCodesAsync(user.Id, ct);
            var match = recoveryCodes.FirstOrDefault(code =>
                code.IsUsable && string.Equals(code.CodeHash, codeHash, StringComparison.Ordinal)
            );
            if (match is not null)
            {
                match.MarkUsed();
                verified = true;
                usedRecoveryCode = true;
                methodAmr = "recovery";
            }
        }
        else if (challenge.OtpHash is not null)
        {
            verified =
                !string.IsNullOrWhiteSpace(command.Code)
                && string.Equals(tokens.Hash(command.Code.Trim()), challenge.OtpHash, StringComparison.Ordinal);
            methodAmr = "otp";
        }
        else if (challenge.MfaMethodId is Guid methodId)
        {
            var method = await mfa.GetMethodByIdAsync(methodId, ct);
            if (method?.SecretCiphertext is not null && !string.IsNullOrWhiteSpace(command.Code))
            {
                // Un código ya usado no vuelve a servir dentro de su ventana.
                verified =
                    protector.TryUnprotect(method.SecretCiphertext, out var secret, out _)
                    && totp.MatchStep(secret, command.Code.Trim(), now) is { } step
                    && method.TryUseTotpStep(step, now);
            }
            methodAmr = "totp";
        }

        if (!verified)
        {
            challenge.RegisterAttempt();
            CentralMfaAttempts.RegisterFailure(user, now);
            await audit.AddAsync(
                AuthAuditLog.Record(
                    user.TenantId,
                    user.Id,
                    AuthAuditAction.MfaFailed,
                    false,
                    request.IpAddress,
                    request.UserAgent,
                    correlation.CorrelationId
                ),
                ct
            );
            await unitOfWork.SaveChangesAsync(ct);
            return Result.Failure<MfaVerifyResponse>(invalid);
        }

        challenge.Consume();
        CentralMfaAttempts.RegisterSuccess(user);

        // Un código de recuperación no marca el dispositivo: se usa justamente cuando el segundo
        // factor habitual no está a mano, así que no prueba que este navegador sea del usuario.
        var rememberDevice = command.RememberDevice && !usedRecoveryCode;

        // Sesión única: si el usuario ya tiene una sesión activa, el mint se difiere —y el pedido viaja
        // en el vale— hasta que confirme el takeover.
        var outcome = await SessionEstablishment.IssueOrRequireTakeoverAsync(
            user,
            tenant,
            ["pwd", methodAmr],
            command.DeviceName,
            mustEnrollMfa: false,
            command.Surface,
            roles,
            issuer,
            sessions,
            takeoverTickets,
            lifetime,
            ct,
            rememberDevice
        );

        if (outcome.TakeoverRequired)
        {
            await audit.AddAsync(
                AuthAuditLog.Record(
                    user.TenantId,
                    user.Id,
                    AuthAuditAction.MfaSucceeded,
                    true,
                    request.IpAddress,
                    request.UserAgent,
                    correlation.CorrelationId,
                    detailsJson: $$"""{"method":"{{methodAmr}}","takeoverRequired":true}"""
                ),
                ct
            );
            await unitOfWork.SaveChangesAsync(ct);
            return Result.Success(
                MfaVerifyResponse.ForTakeover(
                    outcome.TakeoverTicket!.Value.ToString(),
                    (int)LockoutPolicy.TakeoverTicketValidity.TotalSeconds
                ) with
                {
                    PasswordChangeRequired = PasswordChangeRequirement.Applies(user, command.Surface),
                }
            );
        }

        var issued = outcome.Tokens!;

        var deviceToken = await TrustedDeviceIssuer.IssueIfRequestedAsync(
            rememberDevice,
            user,
            mfa,
            tokens,
            audit,
            request,
            correlation,
            ct
        );

        if (usedRecoveryCode)
        {
            await audit.AddAsync(
                AuthAuditLog.Record(
                    user.TenantId,
                    user.Id,
                    AuthAuditAction.RecoveryCodeUsed,
                    true,
                    request.IpAddress,
                    request.UserAgent,
                    correlation.CorrelationId
                ),
                ct
            );
        }

        await audit.AddAsync(
            AuthAuditLog.Record(
                user.TenantId,
                user.Id,
                AuthAuditAction.MfaSucceeded,
                true,
                request.IpAddress,
                request.UserAgent,
                correlation.CorrelationId,
                detailsJson: $$"""{"method":"{{methodAmr}}"}"""
            ),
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
                correlation.CorrelationId
            ),
            ct
        );
        await unitOfWork.SaveChangesAsync(ct);

        return Result.Success(
            MfaVerifyResponse.ForTokens(
                new AuthTokensResponse(issued.AccessToken, issued.RefreshToken, issued.ExpiresInSeconds, deviceToken)
            ) with
            {
                PasswordChangeRequired = PasswordChangeRequirement.Applies(user, command.Surface),
            }
        );
    }
}
