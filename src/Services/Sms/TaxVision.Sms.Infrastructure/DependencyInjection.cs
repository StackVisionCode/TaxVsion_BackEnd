using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Infrastructure.Resilience;
using BuildingBlocks.Infrastructure.Security;
using BuildingBlocks.Permissions;
using BuildingBlocks.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using TaxVision.Sms.Application;
using TaxVision.Sms.Application.Abstractions;
using TaxVision.Sms.Application.Customers.Abstractions;
using TaxVision.Sms.Application.Permissions.Abstractions;
using TaxVision.Sms.Application.Platform.Providers;
using TaxVision.Sms.Application.Providers;
using TaxVision.Sms.Application.RateLimiting.Abstractions;
using TaxVision.Sms.Domain.Providers;
using TaxVision.Sms.Infrastructure.Customers;
using TaxVision.Sms.Infrastructure.Permissions;
using TaxVision.Sms.Infrastructure.Persistence;
using TaxVision.Sms.Infrastructure.Persistence.Repositories;
using TaxVision.Sms.Infrastructure.Providers;
using TaxVision.Sms.Infrastructure.Providers.Platform;
using TaxVision.Sms.Infrastructure.RateLimiting;

namespace TaxVision.Sms.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddSmsInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        var connectionString =
            configuration.GetConnectionString("Default")
            ?? throw new InvalidOperationException("Connection string 'Default' is missing.");

        services.AddDbContext<SmsDbContext>(options => options.UseSqlServer(connectionString));
        services.AddScoped<IUnitOfWork>(provider => provider.GetRequiredService<SmsDbContext>());

        services.AddScoped<ISmsMessageRepository, SmsMessageRepository>();
        services.AddScoped<ISmsOptOutRepository, SmsOptOutRepository>();
        services.AddScoped<IProcessedWebhookRepository, ProcessedWebhookRepository>();
        services.AddScoped<IPendingDeliveryReceiptRepository, PendingDeliveryReceiptRepository>();
        services.AddScoped<Application.Platform.ISmsRateRepository, SmsRateRepository>();

        // V2-F5-L11: participante de la purga de oficinas.
        services.AddScoped<
            BuildingBlocks.Messaging.TenantIntegrationEvents.ITenantPurgeParticipant,
            Persistence.Purge.SmsTenantPurgeParticipant
        >();
        // PB-07: participante del borrado de un cliente.
        services.AddScoped<
            BuildingBlocks.Messaging.CustomerIntegrationEvents.ICustomerErasureParticipant,
            Persistence.Purge.SmsCustomerErasureParticipant
        >();

        // Read model del CRM (solo lectura sobre las tablas ya persistidas).
        services.AddScoped<ISmsReadService, SmsReadService>();
        // CP-08: exportación de los SMS de la oficina.
        services.AddScoped<Application.Messages.Exports.ISmsOfficeExportReader, SmsOfficeExportReader>();

        // V2-F8-L08: conteos de plataforma (cross-tenant) para la consola.
        services.AddScoped<Application.Platform.ISmsPlatformReadService, Persistence.Platform.SmsPlatformReadService>();
        services.TryAddSingleton(TimeProvider.System);

        // P2 — visibilidad por-cliente (kit compartido BuildingBlocks.CustomerVisibility): store de la
        // proyección sobre SmsDbContext + reconciliación (siembra desde Customer con el token M2M de la
        // PlatformTenant) + flag (default OFF hasta sembrar). El consumer se engancha en Program.cs.
        services.AddCustomerVisibilityProjection<SmsDbContext>();
        services.AddScoped<ISmsCustomerAssignmentReader, Customers.SmsCustomerAssignmentReader>();
        services.AddCustomerVisibilityReconciliation<Reconciliation.SmsPlatformTokenProvider>(configuration);
        services.AddOptions<SmsVisibilityOptions>().Bind(configuration.GetSection(SmsVisibilityOptions.SectionName));

        // SMS-16 — política de contacto del cliente: proyección (eventos de Customer) + reconciliación inicial.
        AddCustomerContactPolicy(services, configuration);

        // RBAC Fase 7 — proyección local de permisos consultada por ProjectionPermissionsSource
        // cuando Authorization:PermissionsSource="Projection". La misma instancia scoped satisface
        // el puerto local rico (para los consumers) y el puerto compartido y angosto de
        // BuildingBlocks (para la autorización), evitando dos lecturas separadas del mismo dato.
        services.AddScoped<UserPermissionsProjectionRepository>();
        services.AddScoped<IUserPermissionsProjectionRepository>(sp =>
            sp.GetRequiredService<UserPermissionsProjectionRepository>()
        );
        services.AddScoped<IUserPermissionsProjectionReader>(sp =>
            sp.GetRequiredService<UserPermissionsProjectionRepository>()
        );
        services.AddScoped<IRolePermissionsProjectionRepository, RolePermissionsProjectionRepository>();

        // Pull-recovery (Opción B): ante un miss local de proyección (usuario nunca sincronizado por
        // Sms — p. ej. un permiso nuevo añadido a su rol después del backfill), ProjectionPermissionsSource
        // recupera el snapshot desde Auth por M2M y lo persiste, en vez de 403 fail-closed permanente.
        // Reutiliza el IServiceTokenAcquirer (registrado en AddRateLimitTierQuotas, apunta a Auth).
        services.AddScoped<IUserPermissionsProjectionWriter, PermissionsProjectionWriter>();
        services.AddHttpClient<IPermissionsSnapshotClient, PermissionsSnapshotClient>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<ServiceAuthClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.AuthBaseUrl));
                http.Timeout = TimeSpan.FromSeconds(15);
            }
        );

        // Config del servicio + de proveedores (sección `Sms`).
        services.AddOptions<SmsOptions>().Bind(configuration.GetSection(SmsOptions.SectionName));
        services.AddOptions<SmsProvidersOptions>().Bind(configuration.GetSection(SmsProvidersOptions.SectionName));

        // Adapters agnósticos (keyed DI por atributo) + factory + secretos de webhook.
        services.AddSmsProviders(configuration);

        // Router de plataforma: decide el orden de proveedores (primario + failover) desde la config
        // del servicio. No lo decide el tenant.
        // El orden guardado en la BD va encima del de la configuración.
        services.AddScoped<ISmsProviderRouter>(sp =>
        {
            var providers = sp.GetRequiredService<IOptions<SmsProvidersOptions>>().Value.Providers;
            var overlay = sp.GetRequiredService<SmsProviderOptionsOverlay>();
            return new SmsProviderRouter(
                sp.GetRequiredService<ISmsAdapterFactory>(),
                Options.Create(overlay.Routing()),
                // CA-05: número de códigos por proveedor, solo si la consola eligió usar uno aparte.
                overlay.CodeSending == SmsCodeSending.SharedNumber
                    ? null
                    : code => providers.TryGetValue(code, out var config) ? config.CodesSenderId : null
            );
        });
        AddPlatformProviderSettings(services, configuration);

        // Reintentos + circuit-breaker para las llamadas salientes a proveedores (un HttpClient por adapter HTTP).
        services.AddSingleton(_ => new HttpResiliencePipelineRegistry());
        services.AddHttpClient(
            nameof(Providers.Generic.GenericHttpSmsProvider),
            http => http.Timeout = TimeSpan.FromSeconds(30)
        );
        services.AddHttpClient(
            nameof(Providers.Textmaxx.TextmaxxSmsProvider),
            http => http.Timeout = TimeSpan.FromSeconds(30)
        );
        services.AddHttpClient(
            nameof(Providers.Infobip.InfobipSmsProvider),
            http => http.Timeout = TimeSpan.FromSeconds(30)
        );
        services.AddHttpClient(
            nameof(Providers.Twilio.TwilioSmsProvider),
            http => http.Timeout = TimeSpan.FromSeconds(30)
        );

        AddRateLimitTierQuotas(services, configuration);

        // Job de fondo: reconciliación de estado por pull (backstop de los DLR por webhook). Se auto-desactiva
        // en tiempo de ejecución si Sms:Reconciliation:Enabled=false; el endpoint manual funciona igual.
        services.AddSingleton<Locking.IJobLeaderLock, Locking.JobLeaderLock>();
        services.AddHostedService<Jobs.SmsStatusReconciliationService>();

        return services;
    }

    /// <summary>
    /// Cuentas y orden de los proveedores guardados en la BD (los edita la consola). Los adapters siguen pidiendo
    /// <c>IOptions&lt;SmsProvidersOptions&gt;</c>: ahora es scoped y trae lo guardado encima de la configuración.
    /// </summary>
    private static void AddPlatformProviderSettings(IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<RotatingSecretProtectionOptions>(configuration.GetSection("Encryption"));
        services.AddSingleton<ISmsProviderSecretCipher, SmsProviderSecretCipher>();
        services.AddScoped<ISmsProviderAccountRepository, SmsProviderAccountRepository>();
        services.AddSingleton<SmsProviderSettingsCache>();
        services.AddSingleton<ISmsProviderSettings>(sp => sp.GetRequiredService<SmsProviderSettingsCache>());
        services.AddSingleton<ISmsProviderSettingsReloader>(sp => sp.GetRequiredService<SmsProviderSettingsCache>());
        services.AddSingleton<SmsProviderOptionsOverlay>();
        services.AddSingleton<ISmsRoutingInUse>(sp => sp.GetRequiredService<SmsProviderOptionsOverlay>());
        services.AddScoped<IOptions<SmsProvidersOptions>>(sp =>
            Options.Create(sp.GetRequiredService<SmsProviderOptionsOverlay>().Providers())
        );
        services.AddHostedService<SmsProviderSettingsService>();
        // D-69: al arrancar, las credenciales con la clave anterior pasan a la actual.
        services.AddScoped<SmsProviderSecretReEncryptionStore>();
        services.AddHostedService<SmsProviderSecretReEncryptionJob>();

        services.AddScoped<ISmsProviderConnectionTester, SmsProviderConnectionTester>();
        services
            .AddHttpClient(SmsProviderConnectionTester.ClientName, http => http.Timeout = TimeSpan.FromSeconds(10))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .RedactLoggedHeaders(["Authorization"]);
    }

    // RateLimit Fase 2 — piezas siempre registradas: los lectores concretos de la proyección local
    // (Ef + caché) y el acquirer M2M + HttpPlanRateLimitReader para leer el catálogo de PlanRateLimits
    // de Subscription. El mapeo a BuildingBlocks.RateLimiting.ITenantPlanCodeReader/IPlanRateLimitReader
    // que RateLimitQuotaResolver consume vive en Program.cs, condicional al flag RateLimit:EnforceTierQuotas
    // (OFF por default → fail-open a la cuota base). El consumer que mantiene la proyección corre siempre.
    private static void AddRateLimitTierQuotas(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<ITenantPlanCodeProjectionRepository, TenantPlanCodeProjectionRepository>();
        services.AddScoped<EfTenantPlanCodeReader>();
        services.AddScoped<BuildingBlocks.Infrastructure.RateLimiting.CachedTenantPlanCodeReader>(
            sp => new BuildingBlocks.Infrastructure.RateLimiting.CachedTenantPlanCodeReader(
                sp.GetRequiredService<BuildingBlocks.Caching.ICacheService>(),
                sp.GetRequiredService<EfTenantPlanCodeReader>()
            )
        );
        services.AddScoped<
            BuildingBlocks.RateLimiting.ITenantPlanCodeCacheInvalidator,
            TenantPlanCodeCacheInvalidator
        >();

        services
            .AddOptions<ServiceAuthClientOptions>()
            .Bind(configuration.GetSection(ServiceAuthClientOptions.SectionName));
        services.AddHttpClient<IServiceTokenAcquirer, ServiceTokenAcquirer>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<ServiceAuthClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.AuthBaseUrl));
            }
        );

        // F6 — cobro money-OUT de SMS individuales: cliente M2M hacia el PEP del Wallet (reserve/settle).
        // Reusa el IServiceTokenAcquirer de arriba (actor_type=Service) o el bearer del usuario (on-behalf-of).
        services
            .AddOptions<Wallet.WalletServiceOptions>()
            .Bind(configuration.GetSection(Wallet.WalletServiceOptions.SectionName));
        services.AddHttpClient<
            TaxVision.Sms.Application.Messages.Abstractions.IWalletSpendClient,
            Wallet.WalletSpendClient
        >(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<Wallet.WalletServiceOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = TimeSpan.FromSeconds(15);
            }
        );

        // PW-18: devolución de SMS cobrados que no se entregaron (mismo Wallet, puerto aparte).
        services.AddHttpClient<
            TaxVision.Sms.Application.Messages.Abstractions.IWalletRefundClient,
            Wallet.WalletRefundClient
        >(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<Wallet.WalletServiceOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = TimeSpan.FromSeconds(15);
            }
        );

        services
            .AddOptions<BuildingBlocks.Infrastructure.RateLimiting.SubscriptionClientOptions>()
            .Bind(
                configuration.GetSection(
                    BuildingBlocks.Infrastructure.RateLimiting.SubscriptionClientOptions.SectionName
                )
            );
        services.AddHttpClient<BuildingBlocks.Infrastructure.RateLimiting.HttpPlanRateLimitReader>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<
                    IOptions<BuildingBlocks.Infrastructure.RateLimiting.SubscriptionClientOptions>
                >().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = TimeSpan.FromSeconds(30);
            }
        );
    }

    private static void AddCustomerContactPolicy(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<ICustomerContactPolicyRepository, CustomerContactPolicyRepository>();
        services
            .AddOptions<SmsContactPolicyOptions>()
            .Bind(configuration.GetSection(SmsContactPolicyOptions.SectionName));
        services.AddHttpClient<ISmsCustomerPolicyClient, SmsCustomerPolicyClient>(
            (sp, http) =>
            {
                var own = sp.GetRequiredService<IOptions<SmsContactPolicyOptions>>().Value.CustomerBaseUrl;
                var baseUrl = string.IsNullOrWhiteSpace(own)
                    ? sp.GetRequiredService<IOptions<CustomerVisibilityReconciliationOptions>>().Value.CustomerBaseUrl
                    : own;
                http.BaseAddress = new Uri(NormalizeBaseUrl(baseUrl));
                http.Timeout = TimeSpan.FromSeconds(30);
            }
        );
        services.AddHostedService<CustomerContactPolicyReconciliationJob>();
    }

    private static string NormalizeBaseUrl(string url) => url.EndsWith('/') ? url : url + "/";
}
