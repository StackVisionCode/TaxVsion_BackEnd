using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.AuthIntegrationEvents;

/// <summary>
/// Publicado por Auth ante eventos de seguridad relevantes: reutilización de refresh
/// token, lockout por fuerza bruta, login desde dispositivo nuevo, MFA desactivado.
/// </summary>
[MessageIdentity("BuildingBlocks.Messaging.AuthIntegrationEvents.SecurityAlertIntegrationEvent")]
public sealed record SecurityAlertIntegrationEvent : IntegrationEvent
{
    public required Guid UserId { get; init; }
    public required string AlertType { get; init; }
    public string? IpAddress { get; init; }
    public string? UserAgent { get; init; }
    public string? DetailsJson { get; init; }
}

public static class SecurityAlertType
{
    public const string TokenReuseDetected = "token_reuse_detected";
    public const string RefreshTokenHostMismatch = "refresh_token_host_mismatch";
    public const string AccountLockedOut = "account_locked_out";
    public const string MfaDisabled = "mfa_disabled";
    public const string PasswordChanged = "password_changed";
    public const string EmailChanged = "email_changed";
    public const string PasswordResetSentByOffice = "password_reset_sent_by_office";
    public const string PasswordChangeRequired = "password_change_required";
    public const string AccountSecured = "account_secured";
    public const string MfaResetByOffice = "mfa_reset_by_office";

    /// <summary>Se concedió o retiró el rol Platform Owner; avisa a los Owners.</summary>
    public const string PlatformOwnerChanged = "platform_owner_changed";

    /// <summary>Se creó o reactivó la cuenta de emergencia; avisa a cada operador activo y a la cuenta.</summary>
    public const string BreakGlassCreated = "break_glass_created";

    /// <summary>La cuenta de emergencia venció y quedó desactivada.</summary>
    public const string BreakGlassExpired = "break_glass_expired";

    /// <summary>Nadie revisó la cuenta de emergencia dentro de 24 h (se avisa una sola vez).</summary>
    public const string BreakGlassReviewOverdue = "break_glass_review_overdue";

    /// <summary>Se aprobó una concesión de emergencia sobre una oficina; avisa a los Owners.</summary>
    public const string EmergencyGrantActivated = "emergency_grant_activated";

    /// <summary>Una concesión de emergencia terminó (venció, se revocó o la soltó quien la pidió).</summary>
    public const string EmergencyGrantEnded = "emergency_grant_ended";

    /// <summary>El equipo de seguridad de la plataforma cortó las sesiones del usuario a pedido de su oficina.</summary>
    public const string SessionsRevokedByPlatform = "sessions_revoked_by_platform";

    /// <summary>La cuenta inició sesión desde un navegador y sistema que nunca había usado; avisa solo a la cuenta.</summary>
    public const string NewDeviceSignIn = "new_device_sign_in";

    /// <summary>D-32: el dueño pidió pasar la oficina a este administrador; avisa al que la recibe.</summary>
    public const string OwnershipTransferRequested = "ownership_transfer_requested";

    /// <summary>D-32: se aceptó la transferencia; avisa al dueño anterior, que queda como administrador.</summary>
    public const string OwnershipTransferred = "ownership_transferred";

    /// <summary>D-32: el dueño anterior revirtió la transferencia; avisa a quien la había aceptado.</summary>
    public const string OwnershipTransferReverted = "ownership_transfer_reverted";

    /// <summary>D-31: soporte registró un pedido para quitar el MFA; avisa al correo de la cuenta.</summary>
    public const string MfaResetRequestedBySupport = "mfa_reset_requested_by_support";

    /// <summary>D-31: soporte quitó el MFA; el siguiente inicio de sesión pide configurarlo.</summary>
    public const string MfaResetBySupport = "mfa_reset_by_support";

    /// <summary>D-32 paso 3: soporte registró un cambio de dueño; avisa al dueño actual.</summary>
    public const string OwnerChangeRequestedBySupport = "owner_change_requested_by_support";

    /// <summary>D-32 paso 3: soporte aplicó el cambio de dueño; avisa al dueño anterior.</summary>
    public const string OwnerChangedBySupport = "owner_changed_by_support";
}
