using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Domain;
using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Tenancy;
using BuildingBlocks.TenantTimeZones;
using Microsoft.EntityFrameworkCore;
using TaxVision.Notification.Domain.Authorization;
using TaxVision.Notification.Domain.Directory;
using TaxVision.Notification.Domain.Emailing.Accounts;
using TaxVision.Notification.Domain.Emailing.Campaigns;
using TaxVision.Notification.Domain.Emailing.Layouts;
using TaxVision.Notification.Domain.Emailing.Sending;
using TaxVision.Notification.Domain.Emailing.Templates;
using TaxVision.Notification.Domain.Notifications;
using TaxVision.Notification.Domain.Onboarding;
using TaxVision.Notification.Domain.Permissions;
using TaxVision.Notification.Domain.Preferences;
using TaxVision.Notification.Domain.RateLimiting;
using TaxVision.Notification.Domain.Recipients;
using TaxVision.Notification.Infrastructure.Persistence;

namespace TaxVision.Notification.Infrastructure.Purge;

/// <summary>
/// V2-F5-L11: borra en SQL (sin cargar filas) los logs, correos, plantillas, preferencias y proyecciones de la
/// oficina purgada. Las plantillas y layouts de sistema (TenantId nulo) no se tocan. Sin excepciones legales.
/// </summary>
public sealed class NotificationTenantPurge(NotificationDbContext db) : ITenantPurgeParticipant
{
    public const string ServiceName = "Notification";

    /// <summary>Lo que se borra, hijas antes que sus padres.</summary>
    public static IReadOnlyList<Type> PurgedEntities { get; } =
    [
        typeof(NotificationDispatchAttempt),
        typeof(NotificationLog),
        typeof(SeatGateNotificationLog),
        typeof(CampaignDispatchSend),
        typeof(PushDeviceToken),
        typeof(EmailRecipient),
        typeof(EmailDeliveryLog),
        typeof(OutboundEmailMessage),
        typeof(EmailTemplateVersion),
        typeof(EmailTemplate),
        typeof(EmailLayout),
        typeof(UserNotificationPreference),
        typeof(NotificationRecipientPermissionsProjection),
        typeof(NotificationRecipientRolePermissionsProjection),
        typeof(AuthzUserPermissionsProjection),
        typeof(AuthzRolePermissionsProjection),
        typeof(UserEmailDirectoryEntry),
        typeof(CustomerEmailDirectoryEntry),
        typeof(CustomerContactPolicyProjection),
        typeof(ClientFormNotificationSettingsProjection),
        typeof(TenantPlanCodeProjection),
        typeof(TenantOwnerProjection),
        typeof(CustomerPortalAccountProjection),
        typeof(CustomerAssignmentProjection),
        typeof(TenantTimeZoneProjection),
    ];

    /// <summary>Lo que no se borra y por qué.</summary>
    public static IReadOnlyDictionary<Type, string> KeptEntities { get; } =
        new Dictionary<Type, string>
        {
            // Sin TenantId: el alta aún no tenía oficina; se ubica por OnboardingId.
            [typeof(OnboardingReceiptLookup)] = "Pre-tenant onboarding receipt lookup, keyed by onboarding.",
            // Cuentas de correo de la plataforma: no son de ninguna oficina.
            [typeof(PlatformEmailAccount)] = "Platform email accounts, shared by every office.",
            [typeof(TaxVision.Notification.Domain.Pushing.AppleCallPushAccount)] =
                "Platform Apple call key, shared by every office.",
        };

    public string Service => ServiceName;

    public async Task<TenantPurgeOutcome> PurgeAsync(Guid tenantId, CancellationToken ct)
    {
        if (tenantId == Guid.Empty || tenantId == PlatformTenant.Id)
            return new TenantPurgeOutcome(0);

        long deleted = 0;
        deleted += await ByTenant<NotificationDispatchAttempt>(tenantId, ct);
        deleted += await ByTenant<NotificationLog>(tenantId, ct);
        deleted += await ByTenant<SeatGateNotificationLog>(tenantId, ct);
        deleted += await ByTenant<CampaignDispatchSend>(tenantId, ct);
        deleted += await ByTenant<PushDeviceToken>(tenantId, ct);

        var messages = db.OutboundEmailMessages.IgnoreQueryFilters().Where(m => m.TenantId == tenantId);
        deleted += await db
            .EmailRecipients.IgnoreQueryFilters()
            .Where(r => messages.Any(m => m.Id == r.MessageId))
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .EmailDeliveryLogs.IgnoreQueryFilters()
            .Where(l => messages.Any(m => m.Id == l.MessageId))
            .ExecuteDeleteAsync(ct);
        deleted += await messages.ExecuteDeleteAsync(ct);

        // Solo las de la oficina: las de sistema tienen TenantId nulo.
        var templates = db.EmailTemplates.IgnoreQueryFilters().Where(t => t.TenantId == tenantId);
        deleted += await db
            .EmailTemplateVersions.IgnoreQueryFilters()
            .Where(v => templates.Any(t => t.Id == v.TemplateId))
            .ExecuteDeleteAsync(ct);
        deleted += await templates.ExecuteDeleteAsync(ct);
        deleted += await db.EmailLayouts.IgnoreQueryFilters().Where(l => l.TenantId == tenantId).ExecuteDeleteAsync(ct);

        deleted += await ByTenant<UserNotificationPreference>(tenantId, ct);
        deleted += await ByTenant<NotificationRecipientPermissionsProjection>(tenantId, ct);
        deleted += await ByTenant<NotificationRecipientRolePermissionsProjection>(tenantId, ct);
        deleted += await ByTenant<AuthzUserPermissionsProjection>(tenantId, ct);
        deleted += await ByTenant<AuthzRolePermissionsProjection>(tenantId, ct);
        deleted += await ByTenant<UserEmailDirectoryEntry>(tenantId, ct);
        deleted += await ByTenant<CustomerEmailDirectoryEntry>(tenantId, ct);
        deleted += await ByTenant<CustomerContactPolicyProjection>(tenantId, ct);
        deleted += await ByTenant<ClientFormNotificationSettingsProjection>(tenantId, ct);
        deleted += await ByTenant<TenantPlanCodeProjection>(tenantId, ct);
        deleted += await ByTenant<TenantOwnerProjection>(tenantId, ct);
        deleted += await ByTenant<CustomerPortalAccountProjection>(tenantId, ct);
        deleted += await db.Set<CustomerAssignmentProjection>()
            .IgnoreQueryFilters()
            .Where(a => a.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db.Set<TenantTimeZoneProjection>()
            .IgnoreQueryFilters()
            .Where(p => p.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);

        return new TenantPurgeOutcome(deleted);
    }

    private Task<int> ByTenant<T>(Guid tenantId, CancellationToken ct)
        where T : class, ITenantOwned =>
        db.Set<T>().IgnoreQueryFilters().Where(e => e.TenantId == tenantId).ExecuteDeleteAsync(ct);
}
