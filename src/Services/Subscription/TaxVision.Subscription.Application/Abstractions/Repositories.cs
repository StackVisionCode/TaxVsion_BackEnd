using BuildingBlocks.RateLimiting;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Billing;
using TaxVision.Subscription.Domain.Catalog;
using TaxVision.Subscription.Domain.Entitlements;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.RateLimiting;
using TaxVision.Subscription.Domain.Seats;
using TaxVision.Subscription.Domain.Settings;
using TaxVision.Subscription.Domain.Subscriptions;

namespace TaxVision.Subscription.Application.Abstractions;

public interface IModuleRepository
{
    Task<IReadOnlyList<Module>> GetAllAsync(CancellationToken ct = default);
    Task<Module?> GetByCodeAsync(string code, CancellationToken ct = default);
    Task<Module?> GetByCodeForUpdateAsync(string code, CancellationToken ct = default);
    Task AddAsync(Module module, CancellationToken ct = default);
}

public interface IPlanRepository
{
    Task<IReadOnlyList<SubscriptionPlan>> GetPublishedAsync(CancellationToken ct = default);

    /// <summary>Planes publicados y a la venta, por rango y después por código: lo que se ofrece al público.</summary>
    Task<IReadOnlyList<SubscriptionPlan>> GetOnSaleAsync(CancellationToken ct = default);

    /// <summary>CAT-F2.2 — vista de admin: todos los planes con todas sus versiones (Draft/Published/
    /// Superseded/Archived). AsNoTracking como el resto de reads; para editar usa <see cref="GetByIdForUpdateAsync"/>.</summary>
    Task<IReadOnlyList<SubscriptionPlan>> GetAllAsync(CancellationToken ct = default);

    Task<SubscriptionPlan?> GetByCodeAsync(string code, CancellationToken ct = default);
    Task<SubscriptionPlan?> GetByIdAsync(Guid planId, CancellationToken ct = default);

    /// <summary>Plan trackeado (con versiones e hijas) para autoría; el resto de reads son AsNoTracking.</summary>
    Task<SubscriptionPlan?> GetByIdForUpdateAsync(Guid planId, CancellationToken ct = default);

    /// <summary>CAT-F2.3 — autoría: inserta un plan nuevo (con versión v1 draft inicial).</summary>
    Task AddAsync(SubscriptionPlan plan, CancellationToken ct = default);

    /// <summary>CAT-F2.3 — autoría: existe algún plan con ese code (unicidad case-sensitive, igual que PlanCode).</summary>
    Task<bool> ExistsByCodeAsync(string code, CancellationToken ct = default);
}

public interface ISubscriptionRepository
{
    /// <summary>Con las renovaciones abiertas, las Failed y las del período vigente o siguiente, no toda la historia.</summary>
    Task<TenantSubscription?> GetByTenantIdAsync(Guid tenantId, CancellationToken ct = default);

    /// <summary>Con todas las renovaciones: eventos de cobro por clave y pantallas que muestran el historial.</summary>
    Task<TenantSubscription?> GetWithFullHistoryAsync(Guid tenantId, CancellationToken ct = default);
    Task AddAsync(TenantSubscription subscription, CancellationToken ct = default);

    /// <summary>PayFlow (Fase 16) — idempotencia de internal/subscriptions/activate-from-onboarding.</summary>
    Task<TenantSubscription?> GetByOnboardingIdAsync(Guid onboardingId, CancellationToken ct = default);

    /// <summary>Active subscriptions whose NextRenewalAtUtc has passed. Batch job query —
    /// crosses tenants intentionally (only the scheduler calls this, never a tenant-scoped handler).</summary>
    Task<IReadOnlyList<TenantSubscription>> GetDueForRenewalAsync(
        DateTime nowUtc,
        int batchSize,
        CancellationToken ct = default
    );
    Task<IReadOnlyList<TenantSubscription>> GetExpiredTrialsAsync(
        DateTime nowUtc,
        int batchSize,
        CancellationToken ct = default
    );
    Task<IReadOnlyList<TenantSubscription>> GetSuspendedBeforeAsync(
        DateTime cutoffUtc,
        int batchSize,
        CancellationToken ct = default
    );

    /// <summary>
    /// Suscripciones en cualquiera de esos estados, paginadas por id para poder recorrerlas enteras.
    /// Lo usa el job de anti-entropía: no busca una transición pendiente sino el estado ACTUAL, para
    /// volver a anunciarlo y que los demás servicios converjan.
    /// </summary>
    Task<IReadOnlyList<TenantSubscription>> GetByStatusesAsync(
        IReadOnlyCollection<SubscriptionStatus> statuses,
        Guid afterTenantId,
        int batchSize,
        CancellationToken ct = default
    );
    Task<IReadOnlyList<TenantSubscription>> GetCancelledPastPeriodEndAsync(
        DateTime nowUtc,
        int batchSize,
        CancellationToken ct = default
    );

    /// <summary>Active con el período vencido antes de <paramref name="cutoffUtc"/>, con sus renovaciones.</summary>
    Task<IReadOnlyList<TenantSubscription>> GetActiveWithPeriodEndedBeforeAsync(
        DateTime cutoffUtc,
        int batchSize,
        CancellationToken ct = default
    );
    Task<IReadOnlyList<TenantSubscription>> GetRenewingBetweenAsync(
        DateTime fromUtc,
        DateTime toUtc,
        int batchSize,
        CancellationToken ct = default
    );

    /// <summary>Suscripciones con cancelación programada cuyo acceso termina en la ventana dada. No son las
    /// mismas que las de <see cref="GetRenewingBetweenAsync"/>: éstas no renuevan, terminan.</summary>
    Task<IReadOnlyList<TenantSubscription>> GetAccessEndingBetweenAsync(
        DateTime fromUtc,
        DateTime toUtc,
        int batchSize,
        CancellationToken ct = default
    );

    /// <summary>Admin cross-tenant query — only PlatformAdmin endpoints call this.</summary>
    Task<(IReadOnlyList<TenantSubscription> Items, int TotalCount)> GetPastDueAsync(
        int page,
        int pageSize,
        CancellationToken ct = default
    );

    /// <summary>Ids de tenants suscritos a un plan, paginado por keyset (TenantId &gt; afterTenantId).
    /// Cross-tenant — lo usa el recálculo masivo de entitlements.</summary>
    Task<IReadOnlyList<Guid>> GetTenantIdsByPlanAsync(
        Guid planId,
        Guid afterTenantId,
        int batchSize,
        CancellationToken ct = default
    );

    /// <summary>Ids de todos los tenants con suscripción, paginado por keyset. Lo usa la pausa de capacidades.</summary>
    Task<IReadOnlyList<Guid>> GetTenantIdsAfterAsync(Guid afterTenantId, int batchSize, CancellationToken ct = default);
}

public interface ISubscriptionSeatRepository
{
    Task<SubscriptionSeat?> GetByIdAsync(Guid seatId, Guid tenantId, CancellationToken ct = default);
    Task<IReadOnlyList<SubscriptionSeat>> GetByTenantIdAsync(Guid tenantId, CancellationToken ct = default);

    /// <summary>Los asientos del tenant con sus renovaciones, rastreados para guardar un cambio (p. ej. de ciclo).</summary>
    Task<IReadOnlyList<SubscriptionSeat>> GetByTenantIdForUpdateAsync(Guid tenantId, CancellationToken ct = default);
    Task AddAsync(SubscriptionSeat seat, CancellationToken ct = default);

    /// <summary>Batch job queries — cross-tenant by design, only the scheduler calls these.</summary>
    Task<IReadOnlyList<SubscriptionSeat>> GetDueForRenewalAsync(
        DateTime nowUtc,
        int batchSize,
        CancellationToken ct = default
    );
    Task<IReadOnlyList<SubscriptionSeat>> GetSuspendedBeforeAsync(
        DateTime cutoffUtc,
        int batchSize,
        CancellationToken ct = default
    );
    Task<IReadOnlyList<SubscriptionSeat>> GetCancelledPastPeriodEndAsync(
        DateTime nowUtc,
        int batchSize,
        CancellationToken ct = default
    );
    Task<IReadOnlyList<SubscriptionSeat>> GetRenewingBetweenAsync(
        DateTime fromUtc,
        DateTime toUtc,
        int batchSize,
        CancellationToken ct = default
    );

    /// <summary>Admin cross-tenant query — only PlatformAdmin endpoints call this.</summary>
    Task<(IReadOnlyList<SubscriptionSeat> Items, int TotalCount)> GetExpiredAsync(
        int page,
        int pageSize,
        CancellationToken ct = default
    );
}

/// <summary>Intenciones de compra de asientos por hosted-checkout (el camino redirect, sin método en
/// archivo). Molde: el <c>TenantOnboarding</c> de Auth para la compra por checkout.</summary>
public interface ISeatPurchaseIntentRepository
{
    Task AddAsync(SeatPurchaseIntent intent, CancellationToken ct = default);

    /// <summary>Lectura tenant-scoped (endpoint de estado del tenant).</summary>
    Task<SeatPurchaseIntent?> GetByIdAsync(Guid intentId, Guid tenantId, CancellationToken ct = default);

    /// <summary>La compra de asientos que el tenant dejó a medias y todavía se puede pagar (<c>Pending</c> con
    /// sesión de checkout sin caducar). Es el guard contra el doble cobro al reintentar.</summary>
    Task<SeatPurchaseIntent?> GetOpenByTenantAsync(Guid tenantId, DateTime nowUtc, CancellationToken ct = default);

    /// <summary>SUB-7: intención confirmada que aún no recibió su sesión. Un reintento la reusa y manda la misma clave.</summary>
    Task<SeatPurchaseIntent?> GetUnattachedByTenantAsync(Guid tenantId, CancellationToken ct = default);

    /// <summary>Cross-tenant para el consumer del webhook: ignora el filtro fail-closed; el caller valida el
    /// tenant del evento antes de mutar (mismo patrón que los consumers de resultado de pago).</summary>
    Task<SeatPurchaseIntent?> GetByIdForProvisioningAsync(Guid intentId, CancellationToken ct = default);

    /// <summary>Cross-tenant (job de reconciliación): intenciones <c>Pending</c> con pago ya emitido
    /// (<c>SaaSPaymentId</c> asignado) creadas antes de <paramref name="olderThanUtc"/> — las que pudieron
    /// quedar sin aprovisionar si se perdió el evento de resultado. Ignora el filtro fail-closed; el job
    /// arrastra el <c>TenantId</c> de cada fila.</summary>
    Task<IReadOnlyList<SeatPurchaseIntent>> FindStalePendingWithPaymentAsync(
        DateTime olderThanUtc,
        int batchSize,
        CancellationToken ct = default
    );
}

/// <summary>Intenciones de compra de add-ons por hosted-checkout. Espejo de
/// <see cref="ISeatPurchaseIntentRepository"/>; el guard de doble cobro es por add-on, no por tenant.</summary>
public interface IAddOnPurchaseIntentRepository
{
    Task AddAsync(AddOnPurchaseIntent intent, CancellationToken ct = default);

    /// <summary>Lectura tenant-scoped (endpoint de estado del tenant).</summary>
    Task<AddOnPurchaseIntent?> GetByIdAsync(Guid intentId, Guid tenantId, CancellationToken ct = default);

    /// <summary>SUB-7: intención confirmada que aún no recibió su sesión. Un reintento la reusa y manda la misma clave.</summary>
    Task<AddOnPurchaseIntent?> GetUnattachedByTenantAsync(
        Guid tenantId,
        string addOnCode,
        CancellationToken ct = default
    );

    /// <summary>La compra de ESE add-on que el tenant dejó a medias y todavía se puede pagar. A diferencia de
    /// los asientos, dos add-ons distintos sí pueden estar en curso a la vez: son compras independientes.</summary>
    Task<AddOnPurchaseIntent?> GetOpenByTenantAsync(
        Guid tenantId,
        string addOnCode,
        DateTime nowUtc,
        CancellationToken ct = default
    );

    /// <summary>Todas las intenciones abiertas del tenant (una por add-on distinto). Lo pide el read model
    /// del Account para que el usuario pueda retomar o cancelar aunque pierda el sessionStorage.</summary>
    Task<IReadOnlyList<AddOnPurchaseIntent>> ListOpenByTenantAsync(
        Guid tenantId,
        DateTime nowUtc,
        CancellationToken ct = default
    );

    /// <summary>Cross-tenant para el consumer del webhook: ignora el filtro fail-closed; el caller valida el
    /// tenant del evento antes de mutar.</summary>
    Task<AddOnPurchaseIntent?> GetByIdForProvisioningAsync(Guid intentId, CancellationToken ct = default);

    /// <summary>Cross-tenant (job de reconciliación): intenciones <c>Pending</c> con pago ya emitido creadas
    /// antes de <paramref name="olderThanUtc"/> — las que pudieron quedar sin activar si se perdió el evento.</summary>
    Task<IReadOnlyList<AddOnPurchaseIntent>> FindStalePendingWithPaymentAsync(
        DateTime olderThanUtc,
        int batchSize,
        CancellationToken ct = default
    );
}

/// <summary>Intenciones de renovación/reactivación self-service por hosted-checkout (Expiración/Dunning,
/// Fase 4). Espejo de <see cref="ISeatPurchaseIntentRepository"/>.</summary>
public interface IRenewalCheckoutIntentRepository
{
    Task AddAsync(SubscriptionRenewalIntent intent, CancellationToken ct = default);

    /// <summary>Lectura tenant-scoped (endpoint de estado del tenant).</summary>
    Task<SubscriptionRenewalIntent?> GetByIdAsync(Guid intentId, Guid tenantId, CancellationToken ct = default);

    /// <summary>SUB-7: intención confirmada que aún no recibió su sesión. Un reintento la reusa y manda la misma clave.</summary>
    Task<SubscriptionRenewalIntent?> GetUnattachedByTenantAsync(Guid tenantId, CancellationToken ct = default);

    /// <summary>La renovación que el tenant dejó a medias y todavía se puede pagar. Es el guard contra el
    /// doble cobro al reintentar, igual que en asientos y add-ons.</summary>
    Task<SubscriptionRenewalIntent?> GetOpenByTenantAsync(
        Guid tenantId,
        DateTime nowUtc,
        CancellationToken ct = default
    );

    /// <summary>Cross-tenant para el consumer del webhook: ignora el filtro fail-closed; el caller valida el
    /// tenant del evento antes de mutar.</summary>
    Task<SubscriptionRenewalIntent?> GetByIdForProvisioningAsync(Guid intentId, CancellationToken ct = default);

    /// <summary>Cross-tenant (job de reconciliación): intenciones <c>Pending</c> con pago ya emitido creadas
    /// antes de <paramref name="olderThanUtc"/>. Ignora el filtro fail-closed; el job arrastra el TenantId.</summary>
    Task<IReadOnlyList<SubscriptionRenewalIntent>> FindStalePendingWithPaymentAsync(
        DateTime olderThanUtc,
        int batchSize,
        CancellationToken ct = default
    );
}

/// <summary>Catálogo GLOBAL singleton de precios de asiento (no por tenant) — el equivalente de
/// <see cref="IAddOnDefinitionRepository"/> para seats. Sembrado al arrancar.</summary>
public interface ISeatPricingRepository
{
    /// <summary>Catálogo con sus tramos, AsNoTracking — para resolver el precio al comprar.</summary>
    Task<SeatPricing?> GetAsync(CancellationToken ct = default);

    /// <summary>Catálogo trackeado (con tramos) para editar precios y persistir.</summary>
    Task<SeatPricing?> GetForUpdateAsync(CancellationToken ct = default);
}

public interface ISubscriptionTenantSettingsRepository
{
    Task<SubscriptionTenantSettings?> GetByTenantIdAsync(Guid tenantId, CancellationToken ct = default);
    Task AddAsync(SubscriptionTenantSettings settings, CancellationToken ct = default);
}

public interface IAddOnDefinitionRepository
{
    Task<IReadOnlyList<AddOnDefinition>> GetPublishedAsync(CancellationToken ct = default);

    /// <summary>Todos, en cualquier estado (catálogo de plataforma, F11).</summary>
    Task<IReadOnlyList<AddOnDefinition>> GetAllAsync(CancellationToken ct = default);
    Task<AddOnDefinition?> GetByCodeAsync(string code, CancellationToken ct = default);
    Task<AddOnDefinition?> GetByIdAsync(Guid addOnDefinitionId, CancellationToken ct = default);
    Task AddAsync(AddOnDefinition definition, CancellationToken ct = default);
    Task<AddOnDefinition?> GetByIdForUpdateAsync(Guid addOnDefinitionId, CancellationToken ct = default);
}

public interface ITenantAddOnRepository
{
    Task<TenantAddOn?> GetByIdAsync(Guid tenantAddOnId, Guid tenantId, CancellationToken ct = default);
    Task<IReadOnlyList<TenantAddOn>> GetByTenantIdAsync(Guid tenantId, CancellationToken ct = default);

    /// <summary>Add-ons del tenant trackeados (para mutar y persistir, ej. absorción en upgrade).</summary>
    Task<IReadOnlyList<TenantAddOn>> GetByTenantIdForUpdateAsync(Guid tenantId, CancellationToken ct = default);
    Task AddAsync(TenantAddOn addOn, CancellationToken ct = default);

    /// <summary>Batch job queries — cross-tenant by design, only the scheduler calls these.</summary>
    Task<IReadOnlyList<TenantAddOn>> GetDueForRenewalAsync(
        DateTime nowUtc,
        int batchSize,
        CancellationToken ct = default
    );
    Task<IReadOnlyList<TenantAddOn>> GetSuspendedBeforeAsync(
        DateTime cutoffUtc,
        int batchSize,
        CancellationToken ct = default
    );
    Task<IReadOnlyList<TenantAddOn>> GetCancelledPastPeriodEndAsync(
        DateTime nowUtc,
        int batchSize,
        CancellationToken ct = default
    );
}

public interface ITenantEntitlementSnapshotRepository
{
    Task<TenantEntitlementSnapshot?> GetByTenantIdAsync(Guid tenantId, CancellationToken ct = default);

    /// <summary>SUB-5: <paramref name="expectedPreviousRevision"/> es la revisión sobre la que se calculó (0 si no había
    /// fila). Si otro recálculo avanzó primero, el guardado falla por conflicto y Wolverine reintenta.</summary>
    Task UpsertAsync(TenantEntitlementSnapshot snapshot, long expectedPreviousRevision, CancellationToken ct = default);
}

/// <summary>Plan a la medida: los valores propios de cada oficina, uno por clave.</summary>
public interface ITenantEntitlementOverrideRepository
{
    /// <summary>Todos los de la oficina, vigentes o vencidos (el cálculo decide cuáles aplican).</summary>
    Task<IReadOnlyList<TenantEntitlementOverride>> GetByTenantIdAsync(Guid tenantId, CancellationToken ct = default);

    Task<TenantEntitlementOverride?> GetForUpdateAsync(Guid tenantId, string key, CancellationToken ct = default);

    Task AddAsync(TenantEntitlementOverride item, CancellationToken ct = default);

    void Remove(TenantEntitlementOverride item);

    /// <summary>De todas las oficinas: vencidos cuyo recálculo todavía no se hizo, los más viejos primero.</summary>
    Task<IReadOnlyList<TenantEntitlementOverride>> ListExpiryPendingAsync(
        DateTime nowUtc,
        int take,
        CancellationToken ct = default
    );
}

/// <summary>RateLimit Fase 6 — catálogo completo, consultado por otros servicios vía
/// GET internal/plan-rate-limits (mismo patrón de exposición M2M de datos
/// globales de Subscription que GetInternalPlanPricingHandler).</summary>
public interface IPlanRateLimitRepository
{
    Task<IReadOnlyList<PlanRateLimit>> GetAllAsync(CancellationToken ct = default);

    /// <summary>CAT-F2.6 — autoría: filtra por plan para la pantalla de rate-limit del admin.</summary>
    Task<IReadOnlyList<PlanRateLimit>> GetByPlanCodeAsync(string planCode, CancellationToken ct = default);

    /// <summary>CAT-F2.6 — autoría: la fila específica trackeada para edición.</summary>
    Task<PlanRateLimit?> GetForUpdateAsync(string planCode, RateLimitCategory category, CancellationToken ct = default);

    Task AddAsync(PlanRateLimit rateLimit, CancellationToken ct = default);
}

/// <summary>D12: el perfil por defecto de rate limits (uno solo, de plataforma).</summary>
public interface IRateLimitDefaultProfileRepository
{
    Task<RateLimitDefaultProfile?> GetAsync(CancellationToken ct = default);

    Task<RateLimitDefaultProfile?> GetForUpdateAsync(CancellationToken ct = default);
}

/// <summary>Preferencia de cobro por tenant (Automatic/Manual) junto con los mandates que la
/// respaldan — evidencia legal del consent para cobros recurrentes off-session.</summary>
public interface ITenantBillingPreferenceRepository
{
    Task<TenantBillingPreference?> GetByTenantIdAsync(Guid tenantId, CancellationToken ct = default);
    Task AddAsync(TenantBillingPreference preference, CancellationToken ct = default);
}

/// <summary>Interruptor de capacidades de la plataforma ("Coming soon").</summary>
public interface ICapabilityAvailabilityRepository
{
    Task<CapabilityAvailability?> GetByKeyForUpdateAsync(string key, CancellationToken ct = default);

    Task<IReadOnlyList<CapabilityAvailability>> ListAsync(CancellationToken ct = default);

    /// <summary>Claves en pausa ahora.</summary>
    Task<IReadOnlySet<string>> GetPausedKeysAsync(CancellationToken ct = default);

    Task AddAsync(CapabilityAvailability capability, CancellationToken ct = default);
}

/// <summary>V2-F6-L17: la fila única de topes comerciales de la plataforma.</summary>
public interface IPlatformCommercialSettingsRepository
{
    Task<PlatformCommercialSettings?> GetAsync(CancellationToken ct = default);

    Task<PlatformCommercialSettings?> GetForUpdateAsync(CancellationToken ct = default);
}
