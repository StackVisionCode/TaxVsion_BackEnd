using BuildingBlocks.Infrastructure.RateLimiting;
using BuildingBlocks.Infrastructure.Redis;
using BuildingBlocks.Infrastructure.Security;
using BuildingBlocks.Permissions;
using BuildingBlocks.Persistence;
using BuildingBlocks.PurchaseIntentAmount;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using TaxVision.PaymentApp.Application.Abstractions;
using TaxVision.PaymentApp.Application.Abstractions.Payments;
using TaxVision.PaymentApp.Application.Admin.Queries;
using TaxVision.PaymentApp.Application.RateLimiting.Abstractions;
using TaxVision.PaymentApp.Infrastructure.Observability;
using TaxVision.PaymentApp.Infrastructure.Persistence;
using TaxVision.PaymentApp.Infrastructure.Persistence.Repositories;
using TaxVision.PaymentApp.Infrastructure.Providers;
using TaxVision.PaymentApp.Infrastructure.Providers.Catalog;
using TaxVision.PaymentApp.Infrastructure.Providers.Intellipay;
using TaxVision.PaymentApp.Infrastructure.Providers.PayPal;
using TaxVision.PaymentApp.Infrastructure.Providers.Platform;
using TaxVision.PaymentApp.Infrastructure.Providers.Stripe;
using TaxVision.PaymentApp.Infrastructure.RateLimiting;
using TaxVision.PaymentApp.Infrastructure.Scheduling;
using TaxVision.PaymentApp.Infrastructure.Security;
using TaxVision.PaymentApp.Infrastructure.Subscriptions;

namespace TaxVision.PaymentApp.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddPaymentAppInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        var connectionString =
            configuration.GetConnectionString("Default")
            ?? throw new InvalidOperationException("Connection string 'Default' is missing.");

        services.AddDbContext<PaymentAppDbContext>(options => options.UseSqlServer(connectionString));

        services.AddScoped<IUnitOfWork>(provider => provider.GetRequiredService<PaymentAppDbContext>());

        // V2-F5-L11: participante de la purga de oficinas.
        services.AddScoped<
            BuildingBlocks.Messaging.TenantIntegrationEvents.ITenantPurgeParticipant,
            Persistence.Purge.PaymentAppTenantPurgeParticipant
        >();
        services.AddScoped<ISaaSPaymentRepository, SaaSPaymentRepository>();
        services.AddScoped<ISaaSPaymentReviewReader, SaaSPaymentReviewReader>();
        services.AddScoped<ISaaSPaymentAdminReader, SaaSPaymentAdminReader>();
        services.AddScoped<
            TaxVision.PaymentApp.Application.SaaSPayments.Queries.ICodeReservationPaymentReader,
            CodeReservationPaymentReader
        >();
        services.AddScoped<ITenantRegistry, TenantRegistry>();
        services.AddScoped<IPaymentAuditLogWriter, PaymentAuditLogWriter>();
        // RBAC Fase 6 — ISessionDenylistReader se registra en Program.cs (AddSessionDenylist vive en
        // BuildingBlocks.Web, capa que Infrastructure no debe referenciar).
        services.AddScoped<IPaymentAttemptThrottle, PaymentAttemptThrottle>();
        services.AddScoped<IWebhookEventRepository, WebhookEventRepository>();
        services.AddScoped<ITenantProviderCustomerRepository, TenantProviderCustomerRepository>();
        services.AddScoped<IOnboardingPaymentMethodOverrideRepository, OnboardingPaymentMethodOverrideRepository>();
        services.AddScoped<IPlatformPaymentProviderRepository, PlatformPaymentProviderRepository>();

        services
            .AddOptions<TaxVision.PaymentApp.Application.SaaSPayments.Common.SaaSPaymentChargeOptions>()
            .Bind(
                configuration.GetSection(
                    TaxVision.PaymentApp.Application.SaaSPayments.Common.SaaSPaymentChargeOptions.SectionName
                )
            )
            .Validate(o => o.IsValid(), "PaymentApp:ChargeExecution windows must be positive.")
            .ValidateOnStart();
        services
            .AddOptions<TaxVision.PaymentApp.Application.SaaSPayments.Common.SaaSPaymentRefundOptions>()
            .Bind(
                configuration.GetSection(
                    TaxVision.PaymentApp.Application.SaaSPayments.Common.SaaSPaymentRefundOptions.SectionName
                )
            )
            .Validate(o => o.IsValid(), "PaymentApp:Refunds:DuplicateRequestWindow must be positive.")
            .ValidateOnStart();

        // A dónde puede volver el pagador desde el proveedor (DI igual en todo entorno).
        services.Configure<TaxVision.PaymentApp.Application.Common.HostedCheckout.CheckoutReturnUrlOptions>(
            configuration.GetSection(
                TaxVision.PaymentApp.Application.Common.HostedCheckout.CheckoutReturnUrlOptions.SectionName
            )
        );
        services.AddSingleton<
            TaxVision.PaymentApp.Application.Common.HostedCheckout.ICheckoutReturnUrlGuard,
            TaxVision.PaymentApp.Application.Common.HostedCheckout.CheckoutReturnUrlGuard
        >();

        services.Configure<StripeOptions>(configuration.GetSection(StripeOptions.SectionName));
        services.Configure<IntellipayOptions>(configuration.GetSection(IntellipayOptions.SectionName));
        services.Configure<PayPalOptions>(configuration.GetSection(PayPalOptions.SectionName));
        services.Configure<PaymentMethodCatalogOptions>(
            configuration.GetSection(PaymentMethodCatalogOptions.SectionName)
        );

        services.AddHttpClient<IntellipayGateway>();
        // Este callback corre con el proveedor raíz: lee el overlay (singleton), no el IOptions scoped.
        services.AddHttpClient<PayPalGateway>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<PlatformProviderOptionsOverlay>()
                    .PayPal(sp.GetRequiredService<IOptionsMonitor<PayPalOptions>>().CurrentValue);
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = TimeSpan.FromSeconds(opt.HttpTimeoutSeconds);
            }
        );
        // SEC-L2: verifier offline para webhooks PayPal — fallback cuando el endpoint online cae.
        services
            .AddOptions<PayPalOfflineFallbackOptions>()
            .Bind(configuration.GetSection(PayPalOfflineFallbackOptions.SectionName));
        services.AddHttpClient<PayPalOfflineWebhookVerifier>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptionsMonitor<PayPalOfflineFallbackOptions>>().CurrentValue;
                http.Timeout = TimeSpan.FromSeconds(opt.HttpTimeoutSeconds);
            }
        );
        AddPlatformProviderSettings(services, configuration);
        services.AddPaymentProviders();

        // Cancel hosted-checkout: dispatcher + cancelers por provider. Separado de IPaymentProvider porque no
        // todos los providers soportan cancel real (PayPal, Manual).
        services.AddScoped<StripeHostedCheckoutCanceller>();
        services.AddScoped<PayPalHostedCheckoutCanceller>();
        services.AddScoped<IHostedCheckoutSessionCanceller, DefaultHostedCheckoutSessionCanceller>();

        // Auto-renewal: checkout con guardado para off-session + cobro recurrente.
        // Ambos creators se registran no-keyed para que entren al IEnumerable que indexa el factory
        // por ProviderCode. El handler SIEMPRE pasa por el factory — nunca inyecta
        // IHostedCheckoutSessionCreator directo (el codegen de Wolverine resuelve mal con keyed+default).
        services.AddScoped<IHostedCheckoutSessionCreator, StripeHostedCheckoutSessionCreator>();
        services.AddScoped<IHostedCheckoutSessionCreator, PayPalHostedCheckoutSessionCreator>();
        services.AddScoped<IHostedCheckoutSessionCreatorFactory, HostedCheckoutSessionCreatorFactory>();
        services.AddScoped<IOffSessionCharger, StripeOffSessionCharger>();
        services.AddScoped<IOffSessionChargerFactory, OffSessionChargerFactory>();
        services.AddScoped<IStripePaymentMethodWebhookTranslator, StripePaymentMethodWebhookTranslator>();
        services.AddScoped<IStripeCheckoutCardReader, StripePaymentMethodWebhookTranslator>();
        services.AddScoped<IOffSessionCharger, PayPalOffSessionCharger>();

        services.AddScoped<IOnboardingPaymentMethodCatalog, ConfiguredOnboardingPaymentMethodCatalog>();
        services.AddScoped<IProviderWebhookSecrets, ProviderWebhookSecrets>();
        services.TryAddSingleton<TimeProvider>(TimeProvider.System);

        services.AddTaxVisionRedis(configuration.GetConnectionString("Redis") ?? "localhost:6379");
        services.AddSingleton<IDistributedLockFactory, RedisDistributedLockFactory>();
        services.AddSingleton<IRateCounter, RedisRateCounter>();

        services.AddSingleton<IPaymentAppMetrics, PaymentAppMetrics>();

        // RBAC Fase 7 (RBAC_Hardening_Plan.md) -- proyeccion local de permisos consultada por
        // ProjectionPermissionsSource cuando Authorization:PermissionsSource="Projection". La misma
        // instancia scoped satisface el puerto local rico (para los consumers) y el puerto
        // compartido y angosto de BuildingBlocks (para la autorizacion), evitando dos lecturas
        // separadas del mismo dato.
        services.AddScoped<UserPermissionsProjectionRepository>();
        services.AddScoped<IUserPermissionsProjectionRepository>(sp =>
            sp.GetRequiredService<UserPermissionsProjectionRepository>()
        );
        services.AddScoped<IUserPermissionsProjectionReader>(sp =>
            sp.GetRequiredService<UserPermissionsProjectionRepository>()
        );
        services.AddScoped<IRolePermissionsProjectionRepository, RolePermissionsProjectionRepository>();

        // Proyección local de TenantBillingPreference consumida por el renewal consumer
        // para decidir off-session vs flow manual, sin ir contra Subscription en cada ciclo.
        services.AddScoped<
            TaxVision.PaymentApp.Application.Billing.Abstractions.ITenantBillingPreferenceProjectionRepository,
            TenantBillingPreferenceProjectionRepository
        >();

        AddSubscriptionClient(services, configuration);
        AddRateLimitTierQuotas(services, configuration);
        return services;
    }

    // RateLimit Fase 2 — piezas siempre registradas: el consumer del evento de Subscription
    // (mantiene la proyección al día incluso con el flag apagado) y los lectores concretos. El
    // mapeo a ITenantPlanCodeReader/IPlanRateLimitReader (los que RateLimitQuotaResolver
    // realmente consume) es condicional al flag RateLimit:EnforceTierQuotas — decidido en
    // Program.cs, ANTES de AddTieredRateLimiting().
    private static void AddRateLimitTierQuotas(IServiceCollection services, IConfiguration config)
    {
        // HttpPlanRateLimitReader (BuildingBlocks.Infrastructure.RateLimiting) depende del
        // contrato compartido; PaymentAppServiceTokenAcquirer ya lo implementa (ver
        // AddSubscriptionClient), solo falta el forwarding.
        services.AddTransient<BuildingBlocks.Infrastructure.Security.IServiceTokenAcquirer>(sp =>
            (BuildingBlocks.Infrastructure.Security.IServiceTokenAcquirer)
                sp.GetRequiredService<IPaymentAppServiceTokenAcquirer>()
        );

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

        services.AddHttpClient<HttpPlanRateLimitReader>(
            (sp, http) =>
            {
                var opt =
                    sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<TaxVision.PaymentApp.Infrastructure.Subscriptions.SubscriptionClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = TimeSpan.FromSeconds(30);
            }
        );
    }

    /// <summary>PayFlow (Fase 16) — cierra el price-trust gap: resuelve el precio real de un plan
    /// vía M2M a Subscription en vez de confiar en el valor que enviaba el caller.</summary>
    private static void AddSubscriptionClient(IServiceCollection services, IConfiguration config)
    {
        services.AddOptions<ServiceAuthClientOptions>().Bind(config.GetSection(ServiceAuthClientOptions.SectionName));
        services
            .AddOptions<TaxVision.PaymentApp.Infrastructure.Subscriptions.SubscriptionClientOptions>()
            .Bind(
                config.GetSection(
                    TaxVision.PaymentApp.Infrastructure.Subscriptions.SubscriptionClientOptions.SectionName
                )
            );

        services.AddHttpClient<IPaymentAppServiceTokenAcquirer, PaymentAppServiceTokenAcquirer>(
            (sp, http) =>
            {
                var opt =
                    sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<ServiceAuthClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.AuthBaseUrl));
                http.Timeout = TimeSpan.FromSeconds(30);
            }
        );

        services
            .AddOptions<TaxVision.PaymentApp.Infrastructure.CloudStorage.CloudStorageClientOptions>()
            .Bind(
                config.GetSection(
                    TaxVision.PaymentApp.Infrastructure.CloudStorage.CloudStorageClientOptions.SectionName
                )
            );
        services.AddHttpClient<
            IReceiptDownloadUrlClient,
            TaxVision.PaymentApp.Infrastructure.CloudStorage.CloudStorageReceiptDownloadUrlClient
        >(
            (sp, http) =>
            {
                var opt =
                    sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<TaxVision.PaymentApp.Infrastructure.CloudStorage.CloudStorageClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = TimeSpan.FromSeconds(15);
            }
        );

        services.AddHttpClient<ISubscriptionPlanPricingClient, SubscriptionPlanPricingClient>(
            (sp, http) =>
            {
                var opt =
                    sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<TaxVision.PaymentApp.Infrastructure.Subscriptions.SubscriptionClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = TimeSpan.FromSeconds(30);
            }
        );

        // SEC-M1.C: verifica el HMAC que Subscription/Wallet incluyen en el body del request M2M.
        // Reemplaza el verifier HTTP previo (que no funcionaba por aislamiento TX cross-service, ver
        // feedback_wolverine_transaccion_antes_del_handler.md). RejectUnsigned=false durante rolling
        // deploy; se activa cuando ambas puntas emiten firma.
        services.AddPurchaseIntentAmountVerification(config);
    }

    private static string NormalizeBaseUrl(string url) => url.EndsWith('/') ? url : url + "/";

    /// <summary>
    /// Credenciales de los proveedores de la plataforma guardadas en la BD (editables en la consola). Los adapters siguen
    /// pidiendo <see cref="IOptions{TOptions}"/>: aquí se cambia de dónde salen los valores, por scope. Sin fila en la
    /// BD o sin llave maestra, quedan las variables de entorno.
    /// </summary>
    private static void AddPlatformProviderSettings(IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<RotatingSecretProtectionOptions>(configuration.GetSection("Encryption"));
        services.AddSingleton<IPlatformProviderSecretCipher, PlatformProviderSecretCipher>();
        services.AddSingleton<PlatformProviderSettingsCache>();
        services.AddSingleton<IPlatformProviderSettings>(sp => sp.GetRequiredService<PlatformProviderSettingsCache>());
        services.AddSingleton<IPlatformProviderSettingsReloader>(sp =>
            sp.GetRequiredService<PlatformProviderSettingsCache>()
        );
        services.AddSingleton<PlatformProviderOptionsOverlay>();
        services.AddHostedService<PlatformProviderSettingsService>();
        // D-69: al arrancar, las credenciales con la clave anterior pasan a la actual.
        services.AddScoped<PlatformProviderSecretReEncryptionStore>();
        services.AddHostedService<PlatformProviderSecretReEncryptionJob>();
        services.AddScoped<IPlatformProviderConnectionTester, PlatformProviderConnectionTester>();
        services
            .AddHttpClient(PlatformProviderConnectionTester.ClientName, http => http.Timeout = TimeSpan.FromSeconds(10))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .RedactLoggedHeaders(["Authorization"]);

        services.AddScoped<IOptions<StripeOptions>>(sp =>
            Options.Create(
                sp.GetRequiredService<PlatformProviderOptionsOverlay>()
                    .Stripe(sp.GetRequiredService<IOptionsMonitor<StripeOptions>>().CurrentValue)
            )
        );
        services.AddScoped<IOptions<PayPalOptions>>(sp =>
            Options.Create(
                sp.GetRequiredService<PlatformProviderOptionsOverlay>()
                    .PayPal(sp.GetRequiredService<IOptionsMonitor<PayPalOptions>>().CurrentValue)
            )
        );
        services.AddScoped<IOptions<PayPalOfflineFallbackOptions>>(sp =>
            Options.Create(
                sp.GetRequiredService<PlatformProviderOptionsOverlay>()
                    .PayPalOfflineFallback(
                        sp.GetRequiredService<IOptionsMonitor<PayPalOfflineFallbackOptions>>().CurrentValue
                    )
            )
        );
        services.AddScoped<IOptions<IntellipayOptions>>(sp =>
            Options.Create(
                sp.GetRequiredService<PlatformProviderOptionsOverlay>()
                    .Intellipay(sp.GetRequiredService<IOptionsMonitor<IntellipayOptions>>().CurrentValue)
            )
        );
    }
}
