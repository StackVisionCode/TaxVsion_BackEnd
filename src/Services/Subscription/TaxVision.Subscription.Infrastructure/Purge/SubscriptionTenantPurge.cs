using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Tenancy;
using BuildingBlocks.TenantTimeZones;
using Microsoft.EntityFrameworkCore;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Admin;
using TaxVision.Subscription.Domain.Audit;
using TaxVision.Subscription.Domain.Billing;
using TaxVision.Subscription.Domain.Catalog;
using TaxVision.Subscription.Domain.Entitlements;
using TaxVision.Subscription.Domain.Metrics;
using TaxVision.Subscription.Domain.Migrations;
using TaxVision.Subscription.Domain.Permissions;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.Quotas;
using TaxVision.Subscription.Domain.RateLimiting;
using TaxVision.Subscription.Domain.Seats;
using TaxVision.Subscription.Domain.Settings;
using TaxVision.Subscription.Domain.Subscriptions;
using TaxVision.Subscription.Domain.Usage;
using TaxVision.Subscription.Infrastructure.Persistence;

namespace TaxVision.Subscription.Infrastructure.Purge;

/// <summary>
/// V2-F5-L11: borra en SQL (sin cargar filas) la suscripción de la oficina purgada y todo lo que cuelga de ella:
/// renovaciones, seats, add-ons, intenciones de compra, descuentos, cambios de plan, overrides, uso y proyecciones.
/// El catálogo de planes y las campañas de migración son de plataforma: solo se borra la fila de la oficina. Los
/// cobros de TaxOffix viven en PaymentApp (excepción legal allí), no aquí.
/// </summary>
public sealed class SubscriptionTenantPurge(SubscriptionDbContext db) : ITenantPurgeParticipant
{
    public const string ServiceName = "Subscription";

    /// <summary>Lo que se borra, hijas antes que sus padres.</summary>
    public static IReadOnlyList<Type> PurgedEntities { get; } =
    [
        typeof(TenantSubscriptionRenewal),
        typeof(PendingDowngrade),
        typeof(PlanChangeRequest),
        typeof(OperatorPlanChangeProposal),
        typeof(SubscriptionDiscount),
        typeof(SubscriptionRenewalIntent),
        typeof(TenantSubscription),
        typeof(SubscriptionSeatRenewal),
        typeof(SubscriptionSeat),
        typeof(SeatPurchaseIntent),
        typeof(TenantAddOnRenewal),
        typeof(TenantAddOn),
        typeof(AddOnPurchaseIntent),
        typeof(TenantEntitlementOverride),
        typeof(TenantEntitlementSnapshot),
        typeof(PriceMigrationOffice),
        typeof(SubscriberMigrationOffice),
        typeof(MrrMonthlySnapshotOffice),
        typeof(SubscriptionTenantSettings),
        typeof(SubscriptionAuditLog),
        typeof(TenantUsageSummary),
        typeof(UserPermissionsProjection),
        typeof(RolePermissionsProjection),
        typeof(TenantPlanCodeProjection),
        typeof(TenantTimeZoneProjection),
    ];

    /// <summary>Lo que no se borra y por qué.</summary>
    public static IReadOnlyDictionary<Type, string> KeptEntities { get; } =
        new Dictionary<Type, string>
        {
            // Registro legal (autorización de cobro recurrente), decisión del dueño.
            [typeof(TenantPaymentMandate)] = TenantPurgeLegalExceptions.LegalRecords,
            // Padre del mandato (FK en cascada): borrarlo borraría el mandato.
            [typeof(TenantBillingPreference)] = "Parent of the payment mandates (cascade FK); kept with them.",
            [typeof(SubscriptionPlan)] = "Platform catalog.",
            [typeof(SubscriptionPlanVersion)] = "Platform catalog.",
            [typeof(PlanEntitlementDefinition)] = "Platform catalog.",
            [typeof(PlanFeature)] = "Platform catalog.",
            [typeof(PlanPriceTier)] = "Platform catalog.",
            [typeof(Module)] = "Platform catalog.",
            [typeof(AddOnDefinition)] = "Platform catalog.",
            [typeof(AddOnEntitlementDefinition)] = "Platform catalog.",
            [typeof(AddOnFeature)] = "Platform catalog.",
            [typeof(AddOnPriceEdition)] = "Platform catalog.",
            [typeof(AddOnPriceEditionTier)] = "Platform catalog.",
            [typeof(AddOnPriceTier)] = "Platform catalog.",
            [typeof(SeatPricing)] = "Platform catalog.",
            [typeof(SeatPriceEdition)] = "Platform catalog.",
            [typeof(SeatPriceTier)] = "Platform catalog.",
            [typeof(PlanRateLimit)] = "Platform catalog.",
            [typeof(RateLimitDefaultProfile)] = "Platform catalog.",
            [typeof(PlatformCommercialSettings)] = "Platform commercial caps, no tenant.",
            [typeof(AppliedCatalogRevision)] = "Platform catalog revisions.",
            [typeof(CatalogAuditEntry)] = "Platform catalog audit.",
            [typeof(CapabilityAvailability)] = "Platform capability switch, no tenant.",
            [typeof(PriceMigration)] = "Platform price migration; only its office row is purged.",
            [typeof(SubscriberMigration)] = "Platform subscriber migration; only its office row is purged.",
            [typeof(QuotaEnforcementModeProjection)] = "Platform quota mode, no tenant.",
            [typeof(AdminIdempotencyKey)] = "Platform operator idempotency keys, no tenant; they expire.",
            [typeof(MrrMonthlySnapshot)] = "Platform MRR totals per month, no tenant; only the office rows are purged.",
        };

    public string Service => ServiceName;

    public async Task<TenantPurgeOutcome> PurgeAsync(Guid tenantId, CancellationToken ct)
    {
        if (tenantId == Guid.Empty || tenantId == PlatformTenant.Id)
            return new TenantPurgeOutcome(0);

        long deleted = 0;
        deleted += await ByTenant<TenantSubscriptionRenewal>(tenantId, ct);
        deleted += await ByTenant<PendingDowngrade>(tenantId, ct);
        // Las líneas (tabla propia) caen en cascada con su solicitud; se cuentan antes.
        deleted += await Scope<PlanChangeRequest>(tenantId).SelectMany(r => r.Lines).CountAsync(ct);
        deleted += await ByTenant<PlanChangeRequest>(tenantId, ct);
        deleted += await ByTenant<OperatorPlanChangeProposal>(tenantId, ct);
        deleted += await ByTenant<SubscriptionDiscount>(tenantId, ct);
        deleted += await Scope<SubscriptionRenewalIntent>(tenantId).SelectMany(i => i.Items).CountAsync(ct);
        deleted += await ByTenant<SubscriptionRenewalIntent>(tenantId, ct);
        deleted += await ByTenant<TenantSubscription>(tenantId, ct);
        deleted += await ByTenant<SubscriptionSeatRenewal>(tenantId, ct);
        deleted += await ByTenant<SubscriptionSeat>(tenantId, ct);
        deleted += await ByTenant<SeatPurchaseIntent>(tenantId, ct);
        deleted += await ByTenant<TenantAddOnRenewal>(tenantId, ct);
        deleted += await ByTenant<TenantAddOn>(tenantId, ct);
        deleted += await ByTenant<AddOnPurchaseIntent>(tenantId, ct);
        deleted += await ByTenant<TenantEntitlementOverride>(tenantId, ct);
        deleted += await ByTenant<TenantEntitlementSnapshot>(tenantId, ct);
        deleted += await ByTenant<PriceMigrationOffice>(tenantId, ct);
        deleted += await ByTenant<SubscriberMigrationOffice>(tenantId, ct);
        deleted += await ByTenant<MrrMonthlySnapshotOffice>(tenantId, ct);
        deleted += await ByTenant<SubscriptionTenantSettings>(tenantId, ct);
        deleted += await ByTenant<SubscriptionAuditLog>(tenantId, ct);
        deleted += await ByTenant<TenantUsageSummary>(tenantId, ct);
        deleted += await ByTenant<UserPermissionsProjection>(tenantId, ct);
        deleted += await ByTenant<RolePermissionsProjection>(tenantId, ct);
        deleted += await ByTenant<TenantPlanCodeProjection>(tenantId, ct);
        deleted += await ByTenant<TenantTimeZoneProjection>(tenantId, ct);
        return new TenantPurgeOutcome(
            deleted,
            RetainedLegalExceptions: TenantPurgeLegalExceptions.CodesFor(ServiceName)
        );
    }

    private IQueryable<T> Scope<T>(Guid tenantId)
        where T : class => db.Set<T>().IgnoreQueryFilters().Where(e => EF.Property<Guid>(e, "TenantId") == tenantId);

    private Task<int> ByTenant<T>(Guid tenantId, CancellationToken ct)
        where T : class => Scope<T>(tenantId).ExecuteDeleteAsync(ct);
}
