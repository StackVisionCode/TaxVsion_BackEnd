using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using Wolverine;

namespace TaxVision.Auth.Application.Platform;

/// <summary>
/// V2-F2-L04: acciones de operador que Auth registra en la auditoría de plataforma. Solo con el sello del comando
/// (lo pone la Api para un PlatformAdmin con la auditoría encendida); se arma antes de cambiar nada y se publica
/// después de guardar.
/// </summary>
public static class AuthOperatorAudit
{
    public const string SourceService = "Auth";
    public const string OnboardingResource = "TenantOnboarding";

    public const string TermsVersionPublished = "terms.version_published";
    public const string TermsDraftCreated = "terms.draft_created";
    public const string TermsDraftEdited = "terms.draft_edited";
    public const string TermsDraftDiscarded = "terms.draft_discarded";
    public const string ApplicationAccessPolicyChanged = "application_access.policy_changed";
    public const string PortalAccountLimitPolicyChanged = "application_access.portal_account_limit_changed";
    public const string SessionPolicyUpdated = "session_policy.updated";
    public const string ClosedOfficePortalPolicyUpdated = "closed_office_portal_policy.updated";
    public const string OnboardingViewed = "onboarding.viewed";
    public const string OnboardingResumed = "onboarding.resumed";
    public const string OnboardingUpdatedAndResumed = "onboarding.updated_and_resumed";
    public const string OnboardingForceCompleted = "onboarding.force_completed";
    public const string OnboardingReceiptResent = "onboarding.receipt_resent";
    public const string OnboardingPaymentLinksReplayed = "onboarding.payment_links_replayed";
    public const string OnboardingRegistrationEmailResent = "onboarding.registration_email_resent";
    public const string OnboardingReactivated = "onboarding.reactivated";
    public const string OnboardingCancelledAndRefunded = "onboarding.cancelled_and_refunded";
    public const string UserResource = "User";
    public const string UserPermissionsReprojected = "permissions.user_reprojected";
    public const string TenantAdminRestored = "permissions.tenant_admin_restored";
    public const string PlatformMfaPolicyUpdated = "mfa_policy.platform_updated";

    public static Result<PlatformOperatorActionRecordedIntegrationEvent?> Build(
        PlatformOperatorStamp? stamp,
        PlatformOperatorAction action
    ) => PlatformOperatorAudit.BuildFor(stamp, SourceService, action);

    /// <summary>
    /// El dominio acepta motivos más cortos que <see cref="PlatformReason"/>: solo viaja el que cumple, para no
    /// rechazar un cambio válido. El motivo completo queda en el historial propio de cada acción.
    /// </summary>
    public static string? ReasonOf(string? reason) =>
        PlatformReason.Create(reason) is { IsSuccess: true } parsed ? parsed.Value.Value : null;

    public static async Task PublishAsync(IMessageBus bus, PlatformOperatorActionRecordedIntegrationEvent? record)
    {
        if (record is not null)
            await bus.PublishAsync(record);
    }
}
