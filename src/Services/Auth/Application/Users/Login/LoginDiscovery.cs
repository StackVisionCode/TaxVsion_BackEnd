using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Users.Commands;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Application.Users.Login;

/// <summary>Primer paso: frena la IP abusiva y encuentra la oficina y la cuenta.</summary>
public sealed class LoginDiscovery(
    ILoginThrottler throttler,
    ITenantRegistry tenants,
    IUserRepository users,
    AuthAuditTrail audit,
    IOptions<WorkspaceLoginOptions> workspaceLogin,
    ILogger<LoginDiscovery> logger,
    IPasswordHasher hasher,
    ClosedTenantExportWindow? closedOffice = null
)
{
    public async Task<(LoginAttempt? Attempt, LoginDecision? Refusal)> FindAsync(
        LoginCommand command,
        CancellationToken ct
    )
    {
        // Defensa complementaria al rate limiting del Gateway.
        var retryAfter = await throttler.GetIpRetryAfterAsync(audit.IpAddress, ct);
        if (retryAfter is not null)
        {
            return (
                null,
                LoginDecision.RefusedWithoutSaving(
                    new Error("Auth.LockedOut", "Too many attempts. Try again later.").WithRetryAfter(retryAfter.Value)
                )
            );
        }

        // Respuesta genérica hacia el anónimo (anti-enumeración); el motivo real queda solo en auditoría.
        var tenant = await tenants.GetByIdAsync(command.TenantId, ct);
        // CP-09 (D-91): una oficina cerrada solo sigue si tiene abierto el plazo de descarga del portal.
        if (tenant is null || !tenant.IsActive && closedOffice?.IsOpen(tenant) != true)
            return (null, await RefuseAnonymousAsync(command, """{"reason":"tenant_inactive_or_missing"}""", ct));

        var email = command.Email.Trim().ToLowerInvariant();
        var user = command.AccountKind is { } accountKind
            ? await users.GetByEmailAsync(command.TenantId, email, accountKind, ct)
            : await users.GetByEmailAsync(command.TenantId, email, UserAccountKind.Staff, ct)
                ?? await users.GetByEmailAsync(command.TenantId, email, UserAccountKind.Portal, ct);

        if (user is null)
        {
            // Mismo costo que una contraseña real: el tiempo de respuesta no dice si el email existe.
            PasswordTiming.Equalize(hasher, command.Password);
            return (null, await RefuseAnonymousAsync(command, """{"reason":"unknown_email"}""", ct));
        }

        // Oficina cerrada: solo su cliente del portal, en la web. Los demás, igual que una oficina inactiva.
        if (!tenant.IsActive && closedOffice?.IsPortalDownloadOnly(tenant, user, command.Surface) != true)
        {
            PasswordTiming.Equalize(hasher, command.Password);
            return (null, await RefuseAnonymousAsync(command, """{"reason":"tenant_inactive_or_missing"}""", ct));
        }

        // Sesión de app sin permiso (staff de oficina): igual que un email desconocido. Suma el fallo a la IP pero
        // no a la cuenta, para que esta puerta no bloquee al empleado en el CRM. El motivo queda solo en auditoría.
        if (!MobileSurfacePolicy.Allows(user, command.Surface))
        {
            await throttler.RegisterFailureAsync(audit.IpAddress, ct);
            await audit.RecordAsync(
                command.TenantId,
                user.Id,
                AuthAuditAction.LoginFailed,
                false,
                ct,
                detailsJson: """{"reason":"surface_not_allowed"}"""
            );
            return (null, LoginDecision.Refused(LoginPasswordCheck.InvalidCredentials));
        }

        // V2-F4-L02: el operador entra por la consola; en el CRM, según el modo, se observa o se rechaza.
        if (await WorkspaceOperatorRefusalAsync(command, user, ct) is { } refusal)
            return (null, refusal);

        return (new LoginAttempt(tenant, user, command.DeviceName, command.Surface), null);
    }

    private async Task<LoginDecision?> WorkspaceOperatorRefusalAsync(
        LoginCommand command,
        User user,
        CancellationToken ct
    )
    {
        if (command.Surface != SessionSurface.Workspace || user.ActorType != UserActorType.PlatformAdmin)
            return null;

        switch (workspaceLogin.Value.PlatformAdminMode)
        {
            case WorkspaceLoginPlatformAdminMode.Observe:
                logger.LogWarning(
                    "Operador {UserId} intentó entrar por el login del CRM y no por la consola.",
                    user.Id
                );
                return null;
            case WorkspaceLoginPlatformAdminMode.Reject:
                // Igual que la superficie cerrada: cupo de la IP, nunca de la cuenta; el motivo solo en auditoría.
                await throttler.RegisterFailureAsync(audit.IpAddress, ct);
                await audit.RecordAsync(
                    command.TenantId,
                    user.Id,
                    AuthAuditAction.LoginFailed,
                    false,
                    ct,
                    detailsJson: """{"reason":"workspace_operator_rejected"}"""
                );
                return LoginDecision.Refused(LoginPasswordCheck.InvalidCredentials);
            default:
                return null;
        }
    }

    private async Task<LoginDecision> RefuseAnonymousAsync(
        LoginCommand command,
        string detailsJson,
        CancellationToken ct
    )
    {
        await throttler.RegisterFailureAsync(audit.IpAddress, ct);
        await audit.RecordAsync(
            command.TenantId,
            null,
            AuthAuditAction.LoginFailed,
            false,
            ct,
            detailsJson: detailsJson
        );
        return LoginDecision.Refused(LoginPasswordCheck.InvalidCredentials);
    }
}
