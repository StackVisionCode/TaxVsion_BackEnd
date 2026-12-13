using BuildingBlocks.Infrastructure.RateLimiting;
using BuildingBlocks.Infrastructure.Redis;
using BuildingBlocks.Permissions;
using BuildingBlocks.Persistence;
using BuildingBlocks.PurchaseIntentAmount;
using BuildingBlocks.TenantTimeZones;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Admin.Idempotency;
using TaxVision.Subscription.Application.Catalog;
using TaxVision.Subscription.Application.Catalog.Abstractions;
using TaxVision.Subscription.Application.Catalog.Capabilities;
using TaxVision.Subscription.Application.RateLimiting.Abstractions;
using TaxVision.Subscription.Application.Subscriptions.IntegrationEvents;
using TaxVision.Subscription.Application.Usage;
using TaxVision.Subscription.Infrastructure.Catalog;
using TaxVision.Subscription.Infrastructure.Catalog.Concurrency;
using TaxVision.Subscription.Infrastructure.Growth;
using TaxVision.Subscription.Infrastructure.Permissions;
using TaxVision.Subscription.Infrastructure.Persistence;
using TaxVision.Subscription.Infrastructure.Persistence.Repositories;
using TaxVision.Subscription.Infrastructure.RateLimiting;
using TaxVision.Subscription.Infrastructure.Scheduling;
using TaxVision.Subscription.Infrastructure.ServiceAuth;

namespace TaxVision.Subscription.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddSubscriptionInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        var connectionString =
            configuration.GetConnectionString("Default")
            ?? throw new InvalidOperationException("Connection string 'Default' is missing.");

        services.AddDbContext<SubscriptionDbContext>(options => options.UseSqlServer(connectionString));
        services.Configure<SubscriptionOptions>(configuration.GetSection(SubscriptionOptions.SectionName));

        services.AddScoped<IUnitOfWork>(provider => provider.GetRequiredService<SubscriptionDbContext>());
        // V2-F5-L11: participante de la purga de oficinas.
        services.AddScoped<
            BuildingBlocks.Messaging.TenantIntegrationEvents.ITenantPurgeParticipant,
            Purge.SubscriptionTenantPurge
        >();
        services.Configure<ModuleEditLockOptions>(configuration.GetSection(ModuleEditLockOptions.SectionName));
        services.AddSingleton<IModuleEditSerializer, DistributedModuleEditSerializer>();
        services.AddScoped<ICommercialModuleShadowReconciler, CommercialModuleShadowReconciler>();
        services.AddScoped<IModuleRepository, ModuleRepository>();
        services.AddScoped<IPlanRepository, PlanRepository>();
        services.AddScoped<IRateLimitDefaultProfileRepository, RateLimitDefaultProfileRepository>();
        services.AddScoped<IPlatformCommercialSettingsRepository, PlatformCommercialSettingsRepository>();
        services.AddScoped<IOperatorPlanChangeProposalRepository, OperatorPlanChangeProposalRepository>();
        services.AddScoped<ICapabilityAvailabilityRepository, CapabilityAvailabilityRepository>();
        services.AddScoped<ICapabilityImpactReader, CapabilityImpactReader>();
        services.AddScoped<ISubscriberMigrationRepository, SubscriberMigrationRepository>();
        services.AddScoped<ISubscriberMigrationReads, SubscriberMigrationReads>();
        services.AddScoped<TaxVision.Subscription.Application.Catalog.Migrations.SubscriberMigrationPlanner>();
        // PRC-01: ediciones de precio, vista previa de impacto y migración de precio de add-ons y asientos.
        services.AddScoped<IPriceMigrationRepository, PriceMigrationRepository>();
        services.AddScoped<IPriceHoldingsAcrossTenants, PriceHoldingsAcrossTenants>();
        services.AddScoped<IPriceEditionReads, PriceEditionReads>();
        services.AddScoped<TaxVision.Subscription.Application.Catalog.PriceMigrations.PriceMigrationPlanner>();
        services.AddSubscriptionCatalogRevisions();
        services.AddScoped<ISubscriptionRepository, TenantSubscriptionRepository>();
        services.AddScoped<ISubscriptionDiscountReader, SubscriptionDiscountReader>();
        services.AddScoped<ISubscriptionSeatRepository, SubscriptionSeatRepository>();
        services.AddScoped<ISeatPricingRepository, SeatPricingRepository>();
        services.AddScoped<ISeatPurchaseIntentRepository, SeatPurchaseIntentRepository>();
        services.AddScoped<IRenewalCheckoutIntentRepository, RenewalCheckoutIntentRepository>();
        services.AddScoped<ISubscriptionTenantSettingsRepository, SubscriptionTenantSettingsRepository>();
        services.AddScoped<IAddOnDefinitionRepository, AddOnDefinitionRepository>();
        services.AddScoped<ITenantAddOnRepository, TenantAddOnRepository>();
        services.AddScoped<IAddOnPurchaseIntentRepository, AddOnPurchaseIntentRepository>();
        services.AddScoped<ITenantEntitlementSnapshotRepository, TenantEntitlementSnapshotRepository>();
        services.AddScoped<ITenantEntitlementOverrideRepository, TenantEntitlementOverrideRepository>();
        services.AddScoped<
            TaxVision.Subscription.Application.Entitlements.IEntitlementOverridesAcrossTenants,
            EntitlementOverridesAcrossTenants
        >();
        // Consumo publicado por los dueños de cada cuota (GET subscriptions/me/usage).
        services.AddScoped<ITenantUsageSummaryRepository, TenantUsageSummaryRepository>();
        // Inv. 08 F3: modo de cada cupo vendible que publica su servicio dueño.
        services.AddScoped<
            TaxVision.Subscription.Application.Quotas.IQuotaEnforcementModeRepository,
            QuotaEnforcementModeRepository
        >();
        services.AddScoped<IUsageCommercialDetailReader, UsageCommercialDetailReader>();
        services.AddScoped<ISubscriptionAuditLogWriter, SubscriptionAuditLogWriter>();
        services.AddScoped<IPlanRateLimitRepository, PlanRateLimitRepository>();
        services.AddScoped<ISubscriptionAuditLogRepository, SubscriptionAuditLogRepository>();
        services.AddScoped<ITenantBillingPreferenceRepository, TenantBillingPreferenceRepository>();
        services.AddScoped<IBillingHoldReader, BillingHoldReader>();
        // V2-F6-L07: listados comerciales de plataforma.
        services.AddScoped<ICommercialListingReader, CommercialListingReader>();
        // V2-F6-L08: métricas comerciales y MRR contratado.
        services.AddScoped<
            TaxVision.Subscription.Application.Admin.Queries.ICommercialMetricsReader,
            CommercialMetricsReader
        >();
        // V2-F6-L09: foto mensual del MRR.
        services.AddScoped<IMrrSnapshotRepository, MrrSnapshotRepository>();
        // V2-F6-L19: oficinas cerca de su tope por clave de cupo.
        services.AddScoped<
            TaxVision.Subscription.Application.Quotas.IQuotaUsageAcrossTenants,
            QuotaUsageAcrossTenants
        >();
        // Idempotency-Key de las escrituras de dinero del panel.
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<IAdminIdempotencyKeyRepository, AdminIdempotencyKeyRepository>();
        services.AddScoped<AdminIdempotencyGuard>();

        services.AddTaxVisionRedis(configuration.GetConnectionString("Redis") ?? "localhost:6379");
        services.AddSingleton<IDistributedLockFactory, RedisDistributedLockFactory>();

        // RBAC Fase 7 (RBAC_Hardening_Plan.md) -- Subscription solo recibe la proyeccion de
        // sincronizacion (sin wiring de enforcement: no usa [HasPermission]/PermissionPolicyProvider
        // todavia, eso es Fase 8). Se construye ahora para que ya este al dia cuando esa fase active
        // el mecanismo.
        services.AddScoped<UserPermissionsProjectionRepository>();
        services.AddScoped<IUserPermissionsProjectionRepository>(sp =>
            sp.GetRequiredService<UserPermissionsProjectionRepository>()
        );
        services.AddScoped<IUserPermissionsProjectionReader>(sp =>
            sp.GetRequiredService<UserPermissionsProjectionRepository>()
        );
        services.AddScoped<IRolePermissionsProjectionRepository, RolePermissionsProjectionRepository>();

        // M2M de Subscription (subscription-worker) hacia Auth, CloudStorage y PaymentApp. El referido no recibe
        // descuento (N1); Growth solo se llama para canjear códigos, con su propio cliente (abajo).
        services
            .AddOptions<ServiceAuthClientOptions>()
            .Bind(configuration.GetSection(ServiceAuthClientOptions.SectionName));
        services.AddOptions<GrowthClientOptions>().Bind(configuration.GetSection(GrowthClientOptions.SectionName));

        services.AddHttpClient<ISubscriptionServiceTokenAcquirer, SubscriptionServiceTokenAcquirer>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<ServiceAuthClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.AuthBaseUrl));
                http.Timeout = TimeSpan.FromSeconds(30);
            }
        );
        // Canje de códigos de una oficina con suscripción: cotiza, reserva y confirma en Growth con su cliente propio.
        services
            .AddOptions<GrowthCodesAuthOptions>()
            .Bind(configuration.GetSection(GrowthCodesAuthOptions.SectionName));
        services.AddHttpClient<IGrowthCodesTokenAcquirer, GrowthCodesTokenAcquirer>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<ServiceAuthClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.AuthBaseUrl));
                http.Timeout = TimeSpan.FromSeconds(30);
            }
        );
        services.AddHttpClient<IGrowthCodeRedemptionClient, GrowthCodeRedemptionClient>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<GrowthClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = TimeSpan.FromSeconds(15);
            }
        );
        // Guard de downgrade — solo Auth sabe cuántos usuarios activos hay. Reusa el mismo acquirer y la
        // misma base URL de Auth que el token de servicio.
        // D11: cuánto almacenamiento usa cada oficina (vista previa y job de migraciones).
        services.Configure<CloudStorage.CloudStorageClientOptions>(
            configuration.GetSection(CloudStorage.CloudStorageClientOptions.SectionName)
        );
        services.AddHttpClient<IStorageUsageClient, CloudStorage.CloudStorageUsageClient>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<CloudStorage.CloudStorageClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = TimeSpan.FromSeconds(15);
            }
        );
        services.AddHttpClient<ITenantUserCountClient, Auth.AuthTenantUserCountClient>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<ServiceAuthClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.AuthBaseUrl));
                http.Timeout = TimeSpan.FromSeconds(15);
            }
        );

        // SEC-M1.C — signer HMAC compartido con PaymentApp. Secret vive en env var
        // PurchaseIntentAmountSignature__Secret (misma en Subscription y PaymentApp).
        services.AddPurchaseIntentAmountSigning(configuration);

        // Seats Fase 5 — M2M contra PaymentApp para crear el hosted-checkout de una compra de asientos
        // (tenant sin método en archivo). Reusa el service-token acquirer de arriba.
        services
            .AddOptions<PaymentAppClientOptions>()
            .Bind(configuration.GetSection(PaymentAppClientOptions.SectionName));
        services.AddHttpClient<ISeatCheckoutPaymentClient, PaymentApp.PaymentAppSeatCheckoutClient>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<PaymentAppClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = TimeSpan.FromSeconds(30);
            }
        );

        // B5 — M2M contra PaymentApp para reactivar un seat Suspended/PastDue específico. Mismo molde que
        // el client de arriba; la ruta es POST internal/seats/{seatId}/reactivate-checkout.
        services.AddHttpClient<ISeatReactivationCheckoutClient, PaymentApp.PaymentAppSeatReactivationCheckoutClient>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<PaymentAppClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = TimeSpan.FromSeconds(30);
            }
        );

        // Expiración/Dunning Fase 4 — M2M contra PaymentApp para el hosted-checkout de una renovación/
        // reactivación self-service. Mismo cliente/patrón que el de seats de arriba.
        services.AddHttpClient<IRenewalCheckoutPaymentClient, PaymentApp.PaymentAppRenewalCheckoutClient>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<PaymentAppClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = TimeSpan.FromSeconds(30);
            }
        );

        // Upgrade — M2M contra PaymentApp para cobrar un cambio de plan por redirect, cuando el tenant no
        // tiene método en archivo.
        services.AddHttpClient<IPlanChangeCheckoutPaymentClient, PaymentApp.PaymentAppPlanChangeCheckoutClient>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<PaymentAppClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = TimeSpan.FromSeconds(30);
            }
        );

        // Add-ons — M2M contra PaymentApp para el hosted-checkout de una compra de add-on. Mismo cliente
        // y opciones que los dos de arriba.
        services.AddHttpClient<IAddOnCheckoutPaymentClient, PaymentApp.PaymentAppAddOnCheckoutClient>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<PaymentAppClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = TimeSpan.FromSeconds(30);
            }
        );

        // Update card — M2M contra PaymentApp para abrir una Checkout Session en modo "setup" (sin cobro) que
        // reemplaza la tarjeta default del tenant. Mismo cliente/base URL que los demás.
        services.AddHttpClient<IPaymentMethodSetupClient, PaymentApp.PaymentAppPaymentMethodSetupClient>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<PaymentAppClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = TimeSpan.FromSeconds(30);
            }
        );

        // Tarjeta guardada que muestra la preferencia de cobro: lectura corta, la pantalla no espera más.
        services.AddHttpClient<ISavedCardClient, PaymentApp.PaymentAppSavedCardClient>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<PaymentAppClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = TimeSpan.FromSeconds(5);
            }
        );

        // Payment-options picker — M2M contra PaymentApp para que el Account del Landing pregunte al
        // usuario qué proveedor usar antes de arrancar add-on/seat/renew/plan checkout. Sin esto el
        // landing asumía Stripe por default y rompía al tenant que onboardeó con PayPal.
        services.AddHttpClient<IAccountPaymentOptionsClient, PaymentApp.PaymentAppAccountPaymentOptionsClient>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<PaymentAppClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = TimeSpan.FromSeconds(10);
            }
        );

        // Best-effort cancel contra PaymentApp cuando el usuario cierra la pasarela. Fail-open hacia la red
        // interna: si PaymentApp no responde, el guard local ya marcó Cancelled y la sesión hosted expira
        // sola. El NoOp se queda disponible como clase (tests), pero el registro productivo es el HTTP.
        services.AddHttpClient<IHostedCheckoutCancellationClient, PaymentApp.HostedCheckoutCancellationClient>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<PaymentAppClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = TimeSpan.FromSeconds(5);
            }
        );

        AddPermissionsPullRecovery(services);

        AddRateLimitTierQuotas(services);

        // Zona de cada oficina: eventos de Tenant + reconciliación contra su directorio.
        services.AddTenantTimeZoneProjection<SubscriptionDbContext>();
        // Guard de las rutas de plataforma con {tenantId}: existe la oficina en la proyección local.
        services.AddTenantProjectionRouteDirectory<SubscriptionDbContext>();
        services.AddTenantTimeZoneReconciliation<Reconciliation.SubscriptionTenantTimeZoneTokenProvider>(configuration);
        // Estado administrativo de cada oficina para la reconciliación diaria: mismo directorio y misma URL de Tenant.
        services.AddHttpClient<ITenantStatusDirectory, Reconciliation.TenantStatusDirectoryClient>(
            (sp, http) =>
            {
                var options = sp.GetRequiredService<IOptions<TenantTimeZoneReconciliationOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(options.TenantBaseUrl));
                http.Timeout = TimeSpan.FromSeconds(30);
            }
        );

        return services;
    }

    // Opción B — recuperación pull bajo demanda de permisos. Cuando ProjectionPermissionsSource
    // (BuildingBlocks.Web) no encuentra la fila local, pregunta a Auth en vez de negar sin más:
    // usuario pre-Fase-7 nunca sincronizado, evento perdido o backfill pendiente dejan de ser un 403
    // permanente. Reutiliza el ISubscriptionServiceTokenAcquirer y el ServiceAuthClientOptions que ya
    // apuntan a Auth. Mismo patrón que Customer/Billing/Tasks/etc.
    private static void AddPermissionsPullRecovery(IServiceCollection services)
    {
        services.AddScoped<IUserPermissionsProjectionWriter, PermissionsProjectionWriter>();
        services.AddHttpClient<IPermissionsSnapshotClient, PermissionsSnapshotClient>(
            (sp, http) =>
            {
                var options = sp.GetRequiredService<IOptions<ServiceAuthClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(options.AuthBaseUrl));
                http.Timeout = TimeSpan.FromSeconds(15);
            }
        );
    }

    // RateLimit Fase 2 — piezas siempre registradas: el consumer del evento
    // TenantEntitlementsChangedIntegrationEvent (que este mismo servicio publica; ver remarks en
    // TenantPlanCodeProjection) mantiene la proyección local al día incluso con el flag apagado,
    // y los lectores concretos de esa proyección. NO se registra acá el mapeo a
    // BuildingBlocks.RateLimiting.ITenantPlanCodeReader (eso vive en Program.cs, condicional al
    // flag RateLimit:EnforceTierQuotas, como en Customer/Tenant/Connectors).
    //
    // Caso especial de Subscription para IPlanRateLimitReader: este servicio ES el dueño de la
    // tabla PlanRateLimits y expone el propio endpoint M2M (GET internal/plan-rate-limits)
    // que HttpPlanRateLimitReader llama en TODOS los demás servicios. Apuntar HttpPlanRateLimitReader
    // a sí mismo implicaría un round-trip HTTP + M2M circular para leer un dato que ya está
    // disponible en el mismo proceso vía IPlanRateLimitRepository — auditoría RateLimit hallazgo #2
    // cierra este gap con DirectPlanRateLimitReader (mismo shape que
    // HttpPlanRateLimitReader.FetchCatalogAsync pero sin HTTP, ver RateLimiting/DirectPlanRateLimitReader.cs).
    private static void AddRateLimitTierQuotas(IServiceCollection services)
    {
        services.AddScoped<ITenantPlanCodeProjectionRepository, TenantPlanCodeProjectionRepository>();
        services.AddScoped<EfTenantPlanCodeReader>();
        services.AddScoped<CachedTenantPlanCodeReader>(sp => new CachedTenantPlanCodeReader(
            sp.GetRequiredService<BuildingBlocks.Caching.ICacheService>(),
            sp.GetRequiredService<EfTenantPlanCodeReader>()
        ));
        services.AddScoped<
            BuildingBlocks.RateLimiting.ITenantPlanCodeCacheInvalidator,
            TenantPlanCodeCacheInvalidator
        >();
        services.AddScoped<DirectPlanRateLimitReader>();
        services.AddScoped<TaxVision.Subscription.Application.AddOns.AddOnPurchaseEligibility>();
        services.AddScoped<TaxVision.Subscription.Application.Subscriptions.PlanChangeFitCheck>();
        services.AddScoped<TaxVision.Subscription.Application.Subscriptions.Operator.OperatorPlanChangePreviewer>();
        services.AddScoped<TaxVision.Subscription.Application.Plans.Commands.PublishDraftVersion.PublishVersionPreviewer>();
        services.AddScoped<TaxVision.Subscription.Application.AddOns.TierChange.AddOnTierChangeLoader>();
    }

    private static string NormalizeBaseUrl(string url) => url.EndsWith('/') ? url : url + "/";
}
