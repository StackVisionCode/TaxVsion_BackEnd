using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Quotas;
using BuildingBlocks.Tenancy;
using BuildingBlocks.TenantTimeZones;
using Microsoft.EntityFrameworkCore;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.ChannelControl;
using TaxVision.Campaigns.Domain.Contacts;
using TaxVision.Campaigns.Domain.FreeChannels;
using TaxVision.Campaigns.Domain.Offices;
using TaxVision.Campaigns.Domain.Permissions;
using TaxVision.Campaigns.Domain.RateLimiting;
using TaxVision.Campaigns.Domain.Runs;
using TaxVision.Campaigns.Domain.Scheduling;
using TaxVision.Campaigns.Domain.Senders;
using TaxVision.Campaigns.Domain.Settings;
using TaxVision.Campaigns.Domain.Templates;
using TaxVision.Campaigns.Domain.Unsubscribes;
using TaxVision.Campaigns.Infrastructure.Persistence;

namespace TaxVision.Campaigns.Infrastructure.Purge;

/// <summary>
/// V2-F5-L11: borra en SQL (sin cargar filas) campañas, envíos, contactos, plantillas, agendas, cuotas y proyecciones
/// de la oficina purgada. Conserva las bajas de correo (registro legal).
/// </summary>
public sealed class CampaignsTenantPurge(CampaignsDbContext db) : ITenantPurgeParticipant
{
    public const string ServiceName = "Campaigns";

    /// <summary>Lo que se borra, hijas antes que sus padres.</summary>
    public static IReadOnlyList<Type> PurgedEntities { get; } =
    [
        typeof(CampaignRecipient),
        typeof(CampaignRun),
        typeof(CampaignScheduleHandover),
        typeof(CampaignSchedule),
        typeof(CampaignContent),
        typeof(CampaignSenderSelection),
        typeof(Campaign),
        typeof(CampaignTemplateContent),
        typeof(CampaignTemplate),
        typeof(ContactListMember),
        typeof(ContactList),
        typeof(Contact),
        typeof(SenderProfile),
        typeof(CampaignSmsWindow),
        typeof(OfficeFooterRef),
        typeof(CampaignChannelControlHistoryEntry),
        typeof(CampaignChannelControl),
        typeof(QuotaReservation),
        typeof(QuotaCounter),
        typeof(UserPermissionsProjection),
        typeof(RolePermissionsProjection),
        typeof(TenantPlanCodeProjection),
        typeof(CustomerAssignmentProjection),
        typeof(TenantTimeZoneProjection),
    ];

    /// <summary>Lo que no se borra y por qué.</summary>
    public static IReadOnlyDictionary<Type, string> KeptEntities { get; } =
        new Dictionary<Type, string>
        {
            // Registro legal de bajas (CAN-SPAM), decisión del dueño.
            [typeof(EmailUnsubscribe)] = TenantPurgeLegalExceptions.LegalRecords,
            [typeof(FreeChannelPolicy)] = "Platform policy, no tenant.",
            [typeof(FreeChannelPolicyChange)] = "History of the platform policy, no tenant.",
            [typeof(Persistence.Idempotency.AdminIdempotencyKey)] =
                "Platform operator idempotency keys, no tenant; they expire.",
        };

    public string Service => ServiceName;

    public async Task<TenantPurgeOutcome> PurgeAsync(Guid tenantId, CancellationToken ct)
    {
        if (tenantId == Guid.Empty || tenantId == PlatformTenant.Id)
            return new TenantPurgeOutcome(0);

        long deleted = 0;
        deleted += await ByTenant<CampaignRecipient>(tenantId, ct);
        deleted += await ByTenant<CampaignRun>(tenantId, ct);
        deleted += await ByTenant<CampaignScheduleHandover>(tenantId, ct);
        deleted += await ByTenant<CampaignSchedule>(tenantId, ct);
        deleted += await ByTenant<CampaignContent>(tenantId, ct);
        deleted += await ByTenant<CampaignSenderSelection>(tenantId, ct);
        deleted += await ByTenant<Campaign>(tenantId, ct);
        deleted += await ByTenant<CampaignTemplateContent>(tenantId, ct);
        deleted += await ByTenant<CampaignTemplate>(tenantId, ct);
        deleted += await ByTenant<ContactListMember>(tenantId, ct);
        deleted += await ByTenant<ContactList>(tenantId, ct);
        deleted += await ByTenant<Contact>(tenantId, ct);
        deleted += await ByTenant<SenderProfile>(tenantId, ct);
        deleted += await ByTenant<CampaignSmsWindow>(tenantId, ct);
        deleted += await ByTenant<OfficeFooterRef>(tenantId, ct);
        deleted += await ByTenant<CampaignChannelControlHistoryEntry>(tenantId, ct);
        deleted += await ByTenant<CampaignChannelControl>(tenantId, ct);
        deleted += await ByTenant<QuotaReservation>(tenantId, ct);
        deleted += await ByTenant<QuotaCounter>(tenantId, ct);
        deleted += await ByTenant<UserPermissionsProjection>(tenantId, ct);
        deleted += await ByTenant<RolePermissionsProjection>(tenantId, ct);
        deleted += await ByTenant<TenantPlanCodeProjection>(tenantId, ct);
        deleted += await ByTenant<CustomerAssignmentProjection>(tenantId, ct);
        deleted += await ByTenant<TenantTimeZoneProjection>(tenantId, ct);
        return new TenantPurgeOutcome(
            deleted,
            RetainedLegalExceptions: TenantPurgeLegalExceptions.CodesFor(ServiceName)
        );
    }

    private Task<int> ByTenant<T>(Guid tenantId, CancellationToken ct)
        where T : class =>
        db.Set<T>()
            .IgnoreQueryFilters()
            .Where(e => EF.Property<Guid>(e, "TenantId") == tenantId)
            .ExecuteDeleteAsync(ct);
}
