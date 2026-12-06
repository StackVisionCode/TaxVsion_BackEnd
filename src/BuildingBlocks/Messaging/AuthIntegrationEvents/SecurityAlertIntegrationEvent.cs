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
}
