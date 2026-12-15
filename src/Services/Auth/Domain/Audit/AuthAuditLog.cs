using BuildingBlocks.Domain;

namespace TaxVision.Auth.Domain.Audit;

/// <summary>Registro inmutable (append-only) de eventos de seguridad del servicio Auth.</summary>
public sealed class AuthAuditLog : TenantEntity
{
    private AuthAuditLog() { }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid? UserId { get; private set; }
    public string Action { get; private set; } = default!;
    public string? TargetType { get; private set; }

    /// <summary>Tipo de actor del claim de quien hizo la acción (H-C07); nulo en anónimos y filas viejas.</summary>
    public string? ActorType { get; private set; }
    public Guid? TargetId { get; private set; }
    public string? IpAddress { get; private set; }
    public string? UserAgent { get; private set; }
    public string? CorrelationId { get; private set; }
    public string? DetailsJson { get; private set; }
    public bool Success { get; private set; }
    public DateTime OccurredAtUtc { get; private set; }

    public static AuthAuditLog Record(
        Guid tenantId,
        Guid? userId,
        string action,
        bool success,
        string? ipAddress,
        string? userAgent,
        string? correlationId,
        string? targetType = null,
        Guid? targetId = null,
        string? detailsJson = null,
        string? actorType = null
    )
    {
        var log = new AuthAuditLog
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Action = action,
            Success = success,
            IpAddress = Truncate(ipAddress, 45),
            UserAgent = Truncate(userAgent, 512),
            CorrelationId = Truncate(correlationId, 128),
            TargetType = Truncate(targetType, 32),
            TargetId = targetId,
            ActorType = Truncate(actorType, 32),
            DetailsJson = detailsJson,
            OccurredAtUtc = DateTime.UtcNow,
        };
        log.SetTenant(tenantId);
        return log;
    }

    private static string? Truncate(string? value, int maxLength) =>
        value is null ? null
        : value.Length <= maxLength ? value
        : value[..maxLength];
}

public static class AuthAuditAction
{
    public const string LoginSucceeded = "auth.login.succeeded";
    public const string LoginFailed = "auth.login.failed";
    public const string LoginLockedOut = "auth.login.locked_out";
    public const string MfaChallengeSent = "auth.mfa.challenge_sent";
    public const string MfaSucceeded = "auth.mfa.succeeded";
    public const string MfaFailed = "auth.mfa.failed";
    public const string MfaEnabled = "auth.mfa.enabled";
    public const string MfaDisabled = "auth.mfa.disabled";
    public const string RecoveryCodeUsed = "auth.mfa.recovery_code_used";
    public const string RecoveryCodesRegenerated = "auth.mfa.recovery_codes_regenerated";
    public const string TrustedDeviceAdded = "auth.mfa.trusted_device_added";
    public const string TrustedDeviceRevoked = "auth.mfa.trusted_device_revoked";
    public const string MfaPolicyUpdated = "auth.mfa.policy_updated";
    public const string MfaResetByOffice = "auth.mfa.reset_by_office";
    public const string TokenRefreshed = "auth.token.refreshed";
    public const string TokenReuseDetected = "auth.token.reuse_detected";
    public const string RefreshTokenHostMismatch = "auth.token.host_mismatch";

    // Refresh token presentado en la ruta de otra superficie (web en la móvil o al revés). Solo deja rastro.
    public const string RefreshTokenSurfaceMismatch = "auth.token.surface_mismatch";
    public const string SessionRevoked = "auth.session.revoked";

    // Política de sesión de la plataforma: el cambio (PlatformAdmin) y la sesión cortada por inactividad o máximo.
    public const string SessionPolicyUpdated = "auth.session_policy.updated";

    // CP-09 (D-91): PlatformAdmin cambió los días de descarga del portal tras el cierre de una oficina.
    public const string ClosedOfficePortalPolicyUpdated = "auth.closed_office_portal_policy.updated";
    public const string SessionEndedByPolicy = "auth.session.ended_by_policy";
    public const string AllSessionsRevoked = "auth.session.all_revoked";
    public const string PasswordChanged = "auth.password.changed";
    public const string PasswordResetRequested = "auth.password.reset_requested";
    public const string PasswordResetCompleted = "auth.password.reset_completed";

    // Administración de credenciales por la oficina (03 §13.1): actor en UserId, afectado en TargetId.
    public const string PasswordResetSentByOffice = "auth.password.reset_sent_by_office";

    /// <summary>Un Owner de la plataforma mandó a un operador el link para poner una clave nueva.</summary>
    public const string PasswordResetSentByPlatformOwner = "auth.password.reset_sent_by_platform_owner";
    public const string PasswordResetCancelledByOffice = "auth.password.reset_cancelled_by_office";
    public const string CredentialAdminDenied = "auth.credential_admin.denied";
    public const string PasswordChangeRequired = "auth.password.change_required";
    public const string UserSecured = "auth.user.secured";
    public const string EmailChangeRequestedByOffice = "auth.email.change_requested_by_office";

    /// <summary>Un Owner o Administrator de la plataforma pidió cambiar el email de otro operador.</summary>
    public const string EmailChangeRequestedByPlatformOwner = "auth.email.change_requested_by_platform_owner";
    public const string EmailChangeRequested = "auth.email.change_requested";
    public const string EmailChanged = "auth.email.changed";
    public const string PhoneVerificationRequested = "auth.phone.verification_requested";
    public const string PhoneVerified = "auth.phone.verified";
    public const string PhoneUpdated = "auth.phone.updated";
    public const string InvitationCreated = "auth.invitation.created";
    public const string InvitationAccepted = "auth.invitation.accepted";
    public const string InvitationCancelled = "auth.invitation.cancelled";
    public const string InvitationResent = "auth.invitation.resent";
    public const string UserDeactivated = "auth.user.deactivated";
    public const string UserReactivated = "auth.user.reactivated";
    public const string UserOffboarded = "auth.user.offboarded";

    /// <summary>PB-07: la cuenta de portal de un cliente borrado quedó anonimizada.</summary>
    public const string UserErased = "auth.user.erased";
    public const string UserProfileUpdated = "auth.user.profile_updated";

    /// <summary>PB-08: el miembro del equipo descargó sus datos (perfil, sesiones y auditoría).</summary>
    public const string PersonalDataExported = "auth.privacy.data_exported";

    /// <summary>PB-08: el miembro del equipo pidió el borrado de su cuenta; lo decide la oficina.</summary>
    public const string AccountDeletionRequested = "auth.privacy.deletion_requested";
    public const string UserAvatarUploaded = "auth.user.avatar_uploaded";
    public const string UserAvatarRemoved = "auth.user.avatar_removed";
    public const string UserRolesChanged = "auth.user.roles_changed";
    public const string UserPermissionOverridesChanged = "auth.user.permission_overrides_changed";
    public const string UserSlotPriorityOverridden = "auth.user.slot_priority_overridden";
    public const string UserRestoredAsTenantAdmin = "auth.user.restored_as_tenant_admin";
    public const string RoleCreated = "auth.role.created";
    public const string RoleUpdated = "auth.role.updated";
    public const string RoleDeactivated = "auth.role.deactivated";

    // A4 — reactivar un rol es su propia acción, no un RoleUpdated con detalles: devuelve acceso a
    // todos sus titulares y hay que poder auditarlo por separado (mismo criterio que UserReactivated).
    public const string RoleReactivated = "auth.role.reactivated";

    // Fase A6 — ciclo de vida de dominios (TargetType="TenantDomain", TargetId=domain.Id).
    // Detalles de Cloudflare (status/sslStatus/error) van en DetailsJson: son un detalle
    // de implementación detrás del ACL, no vocabulario propio de auditoría.
    public const string TenantDomainCreated = "tenantdomain.created";
    public const string TenantDomainVerified = "tenantdomain.verified";
    public const string TenantDomainActivated = "tenantdomain.activated";
    public const string TenantDomainDisabled = "tenantdomain.disabled";
    public const string TenantDomainProvisioningFailed = "tenantdomain.provisioning_failed";
    public const string TenantSubdomainChanged = "tenantdomain.subdomain_changed";

    // Auditoría independiente post-Fase-9 del plan de rate limiting: CancelAndRefund
    // (OnboardingAdminController) dispara un reembolso Stripe real y no tenía ningún registro de
    // auditoría — TargetType="TenantOnboarding", TargetId=onboarding.Id.
    public const string OnboardingAdminCancelledAndRefunded = "auth.onboarding_admin.cancelled_and_refunded";

    // OBF-3.1 — rescate manual de onboardings huérfanos (pago cobrado + token Redis vencido o
    // scheduler quemó el intento). TargetType="TenantOnboarding", DetailsJson lleva el motivo del admin.
    public const string OnboardingAdminRegistrationEmailResent = "auth.onboarding_admin.registration_email_resent";
    public const string OnboardingAdminReactivated = "auth.onboarding_admin.reactivated";

    // OBF-2.5 — resend end-user (self-service): botón "Resend" en el fallback del landing. UserId siempre
    // Guid.Empty (anónimo), rate-limitado por reference+IP a nivel endpoint. Útil para auditar abuso del
    // botón o detectar un reference comprometido con flooding.
    public const string OnboardingSelfServiceRegistrationEmailResent =
        "auth.onboarding_selfservice.registration_email_resent";

    // Invariante §4 del plan de rate limiting — categoría M exige rastro incluso al 429 (ver
    // AuthAuditLogRateLimitAuditSink). Success=false siempre; TargetType="RateLimitPolicy",
    // DetailsJson lleva el nombre de la política bloqueada.
    public const string RateLimitBlocked = "auth.ratelimit.blocked";

    /// <summary>
    /// Solo se registra en falla (Host Header Injection / subdominio desconocido). Los
    /// éxitos NO se auditan uno por uno — inundarían la tabla en tráfico normal; ver
    /// TenantHostResolutionMiddleware.
    /// </summary>
    public const string TenantResolutionFailed = "tenantdomain.resolution_failed";

    /// <summary>Fase L1.4 — ver TenantTermsAcceptance/TermsAcceptanceMiddleware.</summary>
    public const string TermsAccepted = "tenant.terms_accepted";

    /// <summary>F0-18: una persona aceptó su propio texto (personal o portal); ver UserTermsAcceptance.</summary>
    public const string UserTermsAccepted = "user.terms_accepted";

    // Expiración/Dunning (Fase 2/6) — corte y reactivación de acceso por facturación (evento de sistema,
    // sin userId ni IP). TargetType="TenantSubscription". DetailsJson lleva el status y las sesiones revocadas.
    public const string SubscriptionAccessBlocked = "auth.subscription.access_blocked";
    public const string SubscriptionAccessRestored = "auth.subscription.access_restored";

    // Account del Landing (TargetType="Session", TargetId=sid). DetailsJson lleva el método de entrada.
    public const string AccountHandoffIssued = "auth.account.handoff_issued";
    public const string AccountSessionStarted = "auth.account.session_started";
    public const string AccountSessionEnded = "auth.account.session_ended";

    // Step-up (reautenticación) antes de acciones sensibles del Account.
    public const string Reauthenticated = "auth.reauth.succeeded";
    public const string ReauthenticationFailed = "auth.reauth.failed";

    // Inv. 05: acceso comercial por aplicación. En Measure se registra lo que se habría denegado; el corte de las
    // sesiones de una aplicación perdida y la sesión cortada al renovar llevan la aplicación en DetailsJson.
    public const string ApplicationAccessWouldDeny = "auth.application_access.would_deny";

    // Inv. 08 F4: en Measure, dar acceso a un cliente más por encima del cupo se deja pasar y se registra.
    public const string PortalClientLimitWouldDeny = "auth.portal_client_limit.would_deny";
    public const string ApplicationSessionsRevoked = "auth.application_access.sessions_revoked";
    public const string ApplicationAccessSessionEnded = "auth.application_access.session_ended";

    // V2-F5-L12: inicio de sesión de solo exportación en una oficina cerrada (evento de seguridad de la oficina).
    public const string ClosedTenantExportLogin = "auth.login.export_only";
}
