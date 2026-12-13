using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Results;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Users.Commands;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Application.Users.Login;

/// <summary>Segundo paso: bloqueo por cuenta, contraseña y si la cuenta y la oficina dejan entrar.</summary>
public sealed class LoginPasswordCheck(
    IPasswordHasher hasher,
    IUserLoginLock loginLock,
    ILoginThrottler throttler,
    AuthAuditTrail audit,
    ApplicationAccessGate applicationAccess
)
{
    public static readonly Error InvalidCredentials = new("Auth.Invalid", "Invalid credentials.");

    public static readonly Error PortalAccountInactive = new(
        "Auth.UserInactive",
        "Your account with this office is no longer active. Please contact your office."
    );

    /// <summary>Devuelve el rechazo, o null si la contraseña vale y el login sigue.</summary>
    public async Task<LoginDecision?> VerifyAsync(
        LoginAttempt attempt,
        string password,
        DateTime now,
        CancellationToken ct
    )
    {
        var user = attempt.User;

        // Lockout autoritativo por cuenta.
        if (user.IsLockedOut(now))
        {
            await audit.RecordAsync(user.TenantId, user.Id, AuthAuditAction.LoginLockedOut, false, ct);
            // Al operador no se le dice que la cuenta está bloqueada: confirmaría que el email existe. El aviso le llega por correo.
            if (user.ActorType == UserActorType.PlatformAdmin)
                return LoginDecision.Refused(InvalidCredentials);
            return LoginDecision.Refused(
                new Error("Auth.LockedOut", "Account is temporarily locked. Try again later.").WithRetryAfter(
                    user.LockoutEndUtc!.Value - now
                )
            );
        }

        if (!hasher.Verify(password, user.PasswordHash))
            return await RefuseBadPasswordAsync(user, now, ct);
        if (hasher.NeedsRehash(user.PasswordHash))
            user.UpgradePasswordHash(hasher.Hash(password));

        // Con la contraseña ya validada no hay enumeración: el portal recibe el motivo para avisar al cliente.
        if (!user.IsActive)
        {
            return await RefuseAsync(
                user,
                """{"reason":"user_inactive"}""",
                user.AccountKind == UserAccountKind.Portal ? PortalAccountInactive : InvalidCredentials,
                ct
            );
        }

        // I-2: cuenta asegurada por la oficina. Igual que una contraseña mala, sin sumar al bloqueo ni dar el motivo.
        if (user.EnsurePasswordSignInAllowed().IsFailure)
            return await RefuseAsync(user, """{"reason":"credential_reset_required"}""", InvalidCredentials, ct);

        // Fase 2 — corte de acceso por facturación: la suscripción del tenant está Suspended/Expired.
        // Se bloquea a empleados y clientes; el TenantAdmin/PlatformAdmin pasa para poder ir a renovar.
        if (BillingAccessPolicy.IsBlockedForBilling(attempt.Tenant, user.ActorType))
        {
            return await RefuseAsync(
                user,
                """{"reason":"subscription_inactive"}""",
                new Error(
                    "Auth.SubscriptionInactive",
                    "This office's subscription is inactive. Please renew to restore access."
                ),
                ct
            );
        }

        // Inv. 05: tras la facturación y antes del MFA, la aplicación sin derecho recibe el motivo de negocio.
        // CP-09 (D-91): la oficina cerrada ya no tiene aplicaciones; su cliente entra solo a descargar.
        if (
            attempt.Tenant.IsActive
            && await applicationAccess.CheckAsync(user, attempt.Surface, "login", ct) is { } notIncluded
        )
            return await RefuseAsync(user, """{"reason":"application_not_included"}""", notIncluded, ct);

        // Los fallos se limpian al abrir la sesión: si sigue el MFA, sus códigos errados suman a los de la contraseña.
        if (user.HasLoginFailures)
            await loginLock.AcquireAsync(user, ct);
        return null;
    }

    private async Task<LoginDecision> RefuseBadPasswordAsync(User user, DateTime now, CancellationToken ct)
    {
        await loginLock.AcquireAsync(user, ct);
        var alreadyLocked = user.IsLockedOut(now);
        if (!alreadyLocked)
            user.RegisterFailedLogin(now, LockoutPolicy.MaxFailedAttempts, LockoutPolicy.LockoutDuration);
        await throttler.RegisterFailureAsync(audit.IpAddress, ct);
        await audit.RecordAsync(
            user.TenantId,
            user.Id,
            AuthAuditAction.LoginFailed,
            false,
            ct,
            detailsJson: """{"reason":"bad_password"}"""
        );

        var justLocked = !alreadyLocked && user.IsLockedOut(now);
        return LoginDecision.Refused(InvalidCredentials, justLocked ? LockedOutAlert(user) : null);
    }

    private async Task<LoginDecision> RefuseAsync(User user, string detailsJson, Error error, CancellationToken ct)
    {
        await audit.RecordAsync(
            user.TenantId,
            user.Id,
            AuthAuditAction.LoginFailed,
            false,
            ct,
            detailsJson: detailsJson
        );
        return LoginDecision.Refused(error);
    }

    private SecurityAlertIntegrationEvent LockedOutAlert(User user) =>
        new()
        {
            TenantId = user.TenantId,
            UserId = user.Id,
            AlertType = SecurityAlertType.AccountLockedOut,
            IpAddress = audit.IpAddress,
            UserAgent = audit.UserAgent,
            CorrelationId = audit.CorrelationId,
        };
}
