using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.Contacts;
using TaxVision.Campaigns.Infrastructure.Persistence;

namespace TaxVision.Campaigns.Infrastructure.Purge;

/// <summary>
/// PB-07: borra o anonimiza lo de un cliente en Campaigns, solo de esa oficina. Los contactos sin baja se borran; los
/// que tienen una baja (TCPA/CAN-SPAM) quedan sin nombre ni vínculo y solo con el destino dado de baja. Las pruebas de
/// consentimiento y las bajas de correo no se tocan. Los destinatarios de envíos quedan sin datos personales (borrarlos
/// rompería los totales del envío). Idempotente.
/// </summary>
public sealed class CampaignsCustomerErasureParticipant(CampaignsDbContext db) : ICustomerErasureParticipant
{
    public const string ServiceName = "Campaigns";
    public const string RetainedOptOut = "OptOut";
    public const string RetainedMarketingConsent = "MarketingConsent";

    public string Service => ServiceName;

    public async Task<CustomerErasureOutcome> EraseAsync(Guid tenantId, Guid customerId, CancellationToken ct)
    {
        if (tenantId == Guid.Empty || tenantId == PlatformTenant.Id || customerId == Guid.Empty)
            return new CustomerErasureOutcome(0, 0);

        var contacts = await db
            .Contacts.IgnoreQueryFilters()
            .Where(c => c.TenantId == tenantId && c.CustomerRef == customerId)
            .Select(c => new { c.Id, c.OptedOutChannels })
            .ToListAsync(ct);
        var contactIds = contacts.Select(c => c.Id).ToList();
        var optedOutIds = contacts.Where(c => c.OptedOutChannels != CampaignChannel.None).Select(c => c.Id).ToList();
        var plainIds = contactIds.Except(optedOutIds).ToList();

        var retained = new List<string>();
        if (
            contactIds.Count > 0
            && await db
                .MarketingConsents.IgnoreQueryFilters()
                .AnyAsync(
                    m => m.TenantId == tenantId && m.ContactId != null && contactIds.Contains(m.ContactId.Value),
                    ct
                )
        )
            retained.Add(RetainedMarketingConsent);
        if (
            optedOutIds.Count > 0
            || await db
                .EmailUnsubscribes.IgnoreQueryFilters()
                .AnyAsync(u => u.TenantId == tenantId && u.CustomerId == customerId, ct)
        )
            retained.Add(RetainedOptOut);

        long deleted = 0;
        long anonymized = 0;
        var now = DateTime.UtcNow;

        // Audiencias: el cliente sale de todas las listas.
        if (contactIds.Count > 0)
            deleted += await db.Set<ContactListMember>()
                .IgnoreQueryFilters()
                .Where(m => m.TenantId == tenantId && contactIds.Contains(m.ContactId))
                .ExecuteDeleteAsync(ct);

        if (plainIds.Count > 0)
            deleted += await db
                .Contacts.IgnoreQueryFilters()
                .Where(c => c.TenantId == tenantId && plainIds.Contains(c.Id))
                .ExecuteDeleteAsync(ct);

        // Con baja: se conserva solo el destino del canal dado de baja, para que se siga respetando.
        if (optedOutIds.Count > 0)
            anonymized += await db
                .Contacts.IgnoreQueryFilters()
                .Where(c => c.TenantId == tenantId && optedOutIds.Contains(c.Id))
                .ExecuteUpdateAsync(
                    s =>
                        s.SetProperty(c => c.Name, (string?)null)
                            .SetProperty(c => c.CustomerRef, (Guid?)null)
                            .SetProperty(c => c.SubscribedChannels, CampaignChannel.None)
                            .SetProperty(
                                c => c.Email,
                                c => c.OptedOutChannels.HasFlag(CampaignChannel.Email) ? c.Email : null
                            )
                            .SetProperty(
                                c => c.PhoneE164,
                                c =>
                                    c.OptedOutChannels.HasFlag(CampaignChannel.Sms)
                                    || c.OptedOutChannels.HasFlag(CampaignChannel.WhatsApp)
                                        ? c.PhoneE164
                                        : null
                            )
                            .SetProperty(c => c.UpdatedAtUtc, now),
                    ct
                );

        // La unidad de un cliente va con su id ("N"); se acepta también el formato con guiones.
        var refN = customerId.ToString("N");
        var refD = customerId.ToString("D");
        anonymized += await db
            .CampaignRecipients.IgnoreQueryFilters()
            .Where(r =>
                r.TenantId == tenantId
                && (r.ContactRef == refN || r.ContactRef == refD)
                && (r.Email != null || r.PhoneE164 != null || r.Name != null || r.Region != null)
            )
            .ExecuteUpdateAsync(
                s =>
                    s.SetProperty(r => r.Email, (string?)null)
                        .SetProperty(r => r.PhoneE164, (string?)null)
                        .SetProperty(r => r.Name, (string?)null)
                        .SetProperty(r => r.Region, (string?)null),
                ct
            );

        // Deja la marca de borrado: un snapshot de asignaciones tardío no lo vuelve a crear.
        deleted += await CustomerAssignmentErasure.ForgetCustomerAsync(db, tenantId, customerId, ct);

        return new CustomerErasureOutcome(anonymized, deleted, Retained: retained);
    }
}
