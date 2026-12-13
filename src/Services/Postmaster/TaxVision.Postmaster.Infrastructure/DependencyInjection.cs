using BuildingBlocks.Infrastructure.RateLimiting;
using BuildingBlocks.Infrastructure.Redis;
using BuildingBlocks.Infrastructure.Resilience;
using BuildingBlocks.Infrastructure.Security;
using BuildingBlocks.Permissions;
using BuildingBlocks.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using TaxVision.Postmaster.Application.Abstractions;
using TaxVision.Postmaster.Application.Common;
using TaxVision.Postmaster.Application.Engagement;
using TaxVision.Postmaster.Application.Feedback;
using TaxVision.Postmaster.Application.Providers;
using TaxVision.Postmaster.Application.RateLimit;
using TaxVision.Postmaster.Application.RateLimiting.Abstractions;
using TaxVision.Postmaster.Application.Sending;
using TaxVision.Postmaster.Application.Sending.Commands.RecordSendResult;
using TaxVision.Postmaster.Application.Suppression;
using TaxVision.Postmaster.Infrastructure.DevMailbox;
using TaxVision.Postmaster.Infrastructure.Feedback;
using TaxVision.Postmaster.Infrastructure.Feedback.Dsn;
using TaxVision.Postmaster.Infrastructure.Feedback.Smtp2Go;
using TaxVision.Postmaster.Infrastructure.Idempotency;
using TaxVision.Postmaster.Infrastructure.Locking;
using TaxVision.Postmaster.Infrastructure.Persistence;
using TaxVision.Postmaster.Infrastructure.Persistence.Repositories;
using TaxVision.Postmaster.Infrastructure.Providers;
using TaxVision.Postmaster.Infrastructure.Providers.Assets;
using TaxVision.Postmaster.Infrastructure.Providers.Connectors;
using TaxVision.Postmaster.Infrastructure.Providers.Smtp;
using TaxVision.Postmaster.Infrastructure.Providers.TenantDirectory;
using TaxVision.Postmaster.Infrastructure.RateLimit;
using TaxVision.Postmaster.Infrastructure.RateLimiting;
using TaxVision.Postmaster.Infrastructure.Seed;

namespace TaxVision.Postmaster.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddPostmasterInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        var connectionString =
            configuration.GetConnectionString("Default")
            ?? throw new InvalidOperationException("Connection string 'Default' is missing.");

        services.AddDbContext<PostmasterDbContext>(options => options.UseSqlServer(connectionString));
        services.AddScoped<IUnitOfWork>(provider => provider.GetRequiredService<PostmasterDbContext>());
        // V2-F5-L11: participante de la purga de oficinas.
        services.AddScoped<
            BuildingBlocks.Messaging.TenantIntegrationEvents.ITenantPurgeParticipant,
            Purge.PostmasterTenantPurgeParticipant
        >();
        // D-82 (PB-07): anonimiza los envíos al cliente borrado.
        services.AddScoped<IPostmasterCustomerErasure, Purge.PostmasterCustomerErasureParticipant>();
        services.AddSecretProtection();
        // F3-01 (D-69): re-cifra con la clave propia lo que quedó con la anterior.
        services.AddScoped<KeyRotation.SecretReEncryptionStore>();
        services.AddHostedService<KeyRotation.SecretReEncryptionJob>();

        services.AddScoped<ISystemEmailProviderRepository, SystemEmailProviderRepository>();
        services.AddScoped<IProviderHealthStatusRepository, ProviderHealthStatusRepository>();
        services.AddScoped<ISentMessageRepository, SentMessageRepository>();
        services.AddScoped<ISuppressionListRepository, SuppressionListRepository>();
        services.AddScoped<IEngagementTrackingRepository, EngagementTrackingRepository>();
        services.AddScoped<IConnectedMailboxRepository, ConnectedMailboxRepository>();
        services.AddScoped<ITenantDirectoryRepository, TenantDirectoryRepository>();
        services.AddScoped<IProviderResolver, ProviderResolver>();
        // SSRF: el relay SMTP se valida y se resuelve antes de conectar.
        services.Configure<SmtpHostGuardOptions>(configuration.GetSection(SmtpHostGuardOptions.SectionName));
        services.AddSingleton<SmtpHostGuard>();
        services.AddScoped<IEmailSender, SmtpEmailSender>();
        services.AddScoped<IConnectedMailboxResolver, ConnectedMailboxResolver>();
        services.AddScoped<IIdempotencyGuard, SqlIdempotencyGuard>();
        services.AddScoped<IDeliveryFeedbackReceiptRepository, DeliveryFeedbackReceiptRepository>();
        services.AddScoped<IUnmatchedDeliveryFeedbackRepository, UnmatchedDeliveryFeedbackRepository>();
        // Idempotency-Key de las escrituras de plataforma.
        services.AddScoped<
            Persistence.Idempotency.IAdminIdempotencyStore,
            Persistence.Idempotency.EfAdminIdempotencyStore
        >();
        // V2-F8-L06: lectura de operación de la consola de plataforma.
        services.AddScoped<
            Application.Operations.IPostmasterOperationsReader,
            Persistence.Operations.PostmasterOperationsReader
        >();
        services.TryAddSingleton(TimeProvider.System);
        AddDeliveryFeedback(services, configuration);
        services.Configure<SystemEmailProviderOptions>(
            configuration.GetSection(SystemEmailProviderOptions.SectionName)
        );
        services.AddHostedService<SystemEmailProviderSeeder>();
        services.AddHostedService<TenantDirectoryBackfillService>();
        services.AddHostedService<MailboxOwnershipBackfillService>();
        services.AddSingleton(
            configuration.GetSection(RecordSendResultRetryOptions.SectionName).Get<RecordSendResultRetryOptions>()
                ?? new RecordSendResultRetryOptions()
        );

        // Reposición de Activity (PMS-03): solo con el flag, una vez y revisada. Ver el plan.
        var activityBackfill =
            configuration
                .GetSection(SentMessageActivityBackfillOptions.SectionName)
                .Get<SentMessageActivityBackfillOptions>()
            ?? new SentMessageActivityBackfillOptions();
        if (activityBackfill.Enabled)
        {
            services.AddSingleton(activityBackfill);
            services.AddHostedService<SentMessageActivityBackfillService>();
        }

        services.AddSingleton(_ => new HttpResiliencePipelineRegistry(
            minimumThroughput: 5,
            onOpened: provider =>
                PostmasterMetrics.CircuitBreakerOpened.Add(1, new KeyValuePair<string, object?>("provider", provider))
        ));
        AddRateLimiting(services, configuration);

        AddCloudStorageAssetFetching(services, configuration);
        AddConnectorsSendClient(services, configuration);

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

        AddRateLimitTierQuotas(services, configuration);
        AddDevMailbox(services, configuration);
        return services;
    }

    // Buzón dev: envuelve los dos caminos de envío (SMTP y buzón conectado); el writer decide si está activo.
    private static void AddDevMailbox(IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<DevMailboxOptions>(configuration.GetSection(DevMailboxOptions.SectionName));
        services.AddSingleton(sp => new DevMailboxWriter(
            sp.GetRequiredService<IOptions<DevMailboxOptions>>().Value,
            sp.GetService<IHostEnvironment>(),
            sp.GetRequiredService<ILogger<DevMailboxWriter>>(),
            sp.GetService<TimeProvider>() ?? TimeProvider.System
        ));
        Decorate<IEmailSender>(
            services,
            (sp, inner) => new DevMailboxEmailSender(inner, sp.GetRequiredService<DevMailboxWriter>())
        );
        Decorate<IConnectedMailboxSender>(
            services,
            (sp, inner) => new DevMailboxConnectedMailboxSender(inner, sp.GetRequiredService<DevMailboxWriter>())
        );
    }

    // Reemplaza el último registro de TService por un decorador con el mismo ciclo de vida.
    private static void Decorate<TService>(
        IServiceCollection services,
        Func<IServiceProvider, TService, TService> decorate
    )
        where TService : class
    {
        var original = services.Last(d => d.ServiceType == typeof(TService));
        var index = services.IndexOf(original);
        services[index] = ServiceDescriptor.Describe(
            typeof(TService),
            sp => decorate(sp, (TService)CreateOriginal(sp, original)),
            original.Lifetime
        );
    }

    private static object CreateOriginal(IServiceProvider sp, ServiceDescriptor descriptor) =>
        descriptor.ImplementationInstance
        ?? descriptor.ImplementationFactory?.Invoke(sp)
        ?? ActivatorUtilities.CreateInstance(sp, descriptor.ImplementationType!);

    // RateLimit Fase 2 — piezas siempre registradas: el consumer del evento de Subscription
    // (mantiene la proyección al día incluso con el flag apagado) y los lectores concretos. El
    // mapeo a ITenantPlanCodeReader/IPlanRateLimitReader (los que RateLimitQuotaResolver
    // realmente consume) es condicional al flag RateLimit:EnforceTierQuotas — decidido en
    // Program.cs, ANTES de AddTieredRateLimiting().
    private static void AddRateLimitTierQuotas(IServiceCollection services, IConfiguration configuration)
    {
        // HttpPlanRateLimitReader (BuildingBlocks.Infrastructure.RateLimiting) depende del
        // contrato compartido; PostmasterServiceTokenAcquirer ya lo implementa (ver
        // AddCloudStorageAssetFetching), solo falta el forwarding.
        services.AddTransient<BuildingBlocks.Infrastructure.Security.IServiceTokenAcquirer>(sp =>
            (BuildingBlocks.Infrastructure.Security.IServiceTokenAcquirer)
                sp.GetRequiredService<IPostmasterServiceTokenAcquirer>()
        );

        services.AddScoped<ITenantPlanCodeProjectionRepository, TenantPlanCodeProjectionRepository>();
        services.AddScoped<EfTenantPlanCodeReader>();
        // Gate de módulo Fase 1 — lector de módulos (fuente en Program.cs).
        services.AddCachedTenantEntitlementModulesReader<TaxVision.Postmaster.Infrastructure.RateLimiting.EfTenantEntitlementModulesReader>();
        services.AddScoped<CachedTenantPlanCodeReader>(sp => new CachedTenantPlanCodeReader(
            sp.GetRequiredService<BuildingBlocks.Caching.ICacheService>(),
            sp.GetRequiredService<EfTenantPlanCodeReader>()
        ));
        services.AddScoped<
            BuildingBlocks.RateLimiting.ITenantPlanCodeCacheInvalidator,
            TenantPlanCodeCacheInvalidator
        >();

        services
            .AddOptions<SubscriptionClientOptions>()
            .Bind(configuration.GetSection(SubscriptionClientOptions.SectionName));
        services.AddHttpClient<HttpPlanRateLimitReader>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<SubscriptionClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = TimeSpan.FromSeconds(30);
            }
        );
    }

    /// <summary>
    /// Avisos de entrega por proveedor: el traductor del webhook siempre; la consulta de respaldo se registra
    /// siempre y sin API key queda apagada (<c>IsEnabled = false</c>) mientras el webhook sigue funcionando.
    /// Registrar según la configuración cambiaría la forma del contenedor y el código pregenerado de Wolverine
    /// tomaría los pollers scoped desde la raíz.
    /// </summary>
    private static void AddDeliveryFeedback(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<IDeliveryFeedbackCapabilities, DeliveryFeedbackCapabilities>();
        services.AddSingleton<IDeliveryFeedbackTranslator, Smtp2GoWebhookFeedbackTranslator>();
        // Avisos de no entrega que llegan al buzón de la oficina (los lee Connectors).
        services.AddSingleton<IDeliveryFeedbackTranslator, DsnFeedbackTranslator>();
        services.AddSingleton<JobLeaderLock>();
        services
            .AddOptions<DeliveryFeedbackReconciliationOptions>()
            .Bind(configuration.GetSection(DeliveryFeedbackReconciliationOptions.SectionName))
            .Validate(o => o.EngagementLookbackHours > 0, "DeliveryFeedback:EngagementLookbackHours must be positive.")
            .Validate(
                o =>
                    o.MaxEngagementEventsPerRun
                        is > 0
                            and <= DeliveryFeedbackReconciliationOptions.MaxEngagementEventsPerRunLimit,
                $"DeliveryFeedback:MaxEngagementEventsPerRun must be between 1 and {DeliveryFeedbackReconciliationOptions.MaxEngagementEventsPerRunLimit}."
            )
            .ValidateOnStart();

        services.Configure<Smtp2GoFeedbackOptions>(configuration.GetSection(Smtp2GoFeedbackOptions.SectionName));
        services.AddSingleton<Smtp2GoStoredApiKey>();
        services
            .AddHttpClient<Smtp2GoActivityFeedbackPoller>(ConfigureSmtp2GoClient)
            .RedactLoggedHeaders([Smtp2GoActivityFeedbackPoller.ApiKeyHeader]);
        // Sin redirecciones: la llave nueva no sale de SMTP2GO.
        services
            .AddHttpClient<IActivityApiKeyTester, Smtp2GoActivityApiKeyTester>(ConfigureSmtp2GoClient)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false })
            .RedactLoggedHeaders([Smtp2GoActivityFeedbackPoller.ApiKeyHeader]);
        services.AddScoped<IDeliveryFeedbackPoller>(sp => sp.GetRequiredService<Smtp2GoActivityFeedbackPoller>());
        services.AddScoped<IEngagementFeedbackPoller>(sp => sp.GetRequiredService<Smtp2GoActivityFeedbackPoller>());
    }

    private static void ConfigureSmtp2GoClient(IServiceProvider services, HttpClient http)
    {
        http.BaseAddress = new Uri(services.GetRequiredService<IOptions<Smtp2GoFeedbackOptions>>().Value.BaseUrl);
        http.Timeout = TimeSpan.FromSeconds(20);
    }

    /// <summary>Si no hay Redis configurado (dev local) se degrada a un limiter no-op — mismo criterio que Signature Fase 4.</summary>
    private static void AddRateLimiting(IServiceCollection services, IConfiguration configuration)
    {
        var redisConnectionString = configuration.GetConnectionString("Redis");
        if (!string.IsNullOrWhiteSpace(redisConnectionString))
        {
            services.AddTaxVisionRedis(redisConnectionString);
            services.AddSingleton<IRateCounter, RedisRateCounter>();
            services.AddSingleton<IEmailProviderRateLimiter, RedisEmailProviderRateLimiter>();
        }
        else
        {
            services.AddSingleton<IEmailProviderRateLimiter, NoOpEmailProviderRateLimiter>();
        }
    }

    private static void AddCloudStorageAssetFetching(IServiceCollection services, IConfiguration configuration)
    {
        services
            .AddOptions<ServiceAuthClientOptions>()
            .Bind(configuration.GetSection(ServiceAuthClientOptions.SectionName));
        services
            .AddOptions<CloudStorageClientOptions>()
            .Bind(configuration.GetSection(CloudStorageClientOptions.SectionName));
        services.AddOptions<TenantClientOptions>().Bind(configuration.GetSection(TenantClientOptions.SectionName));

        // Fase 13 (hardening) — timeout 30s fijo en los 3 clientes M2M salientes de Postmaster, mismo
        // valor que Correspondence/Connectors ya usan en este mismo esfuerzo (ver ConnectorsClient/
        // PostmasterClient en Correspondence.Infrastructure.DependencyInjection) — consistencia entre
        // servicios y evita que una caída de Auth/CloudStorage cuelgue hasta el default de 100s.
        services.AddHttpClient<IPostmasterServiceTokenAcquirer, PostmasterServiceTokenAcquirer>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<ServiceAuthClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.AuthBaseUrl));
                http.Timeout = TimeSpan.FromSeconds(30);
            }
        );

        services.AddHttpClient<IInlineAssetFetcher, CloudStorageInlineAssetFetcher>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<CloudStorageClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = TimeSpan.FromSeconds(30);
            }
        );

        services.AddHttpClient<IOutboundAttachmentFetcher, CloudStorageOutboundAttachmentFetcher>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<CloudStorageClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = TimeSpan.FromSeconds(30);
            }
        );

        // Solo lo usa el backfill de arranque; el camino de envío nunca llama a Tenant por red.
        services.AddHttpClient<ITenantDirectoryClient, TenantDirectoryClient>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<TenantClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = TimeSpan.FromSeconds(30);
            }
        );
    }

    private static void AddConnectorsSendClient(IServiceCollection services, IConfiguration configuration)
    {
        services
            .AddOptions<ConnectorsClientOptions>()
            .Bind(configuration.GetSection(ConnectorsClientOptions.SectionName));

        // El tope NO es el de los otros clientes (30 s): Connectors espera hasta 30 s al proveedor del buzón y Postmaster
        // tiene que aguantar más que eso, o se rinde antes de que llegue el error que dispara el respaldo por el correo
        // del sistema (ver ConnectorsClientOptions.TimeoutSeconds).
        services.AddHttpClient<IConnectedMailboxSender, ConnectorsSendClient>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<ConnectorsClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = opt.EffectiveTimeout;
            }
        );
        // Reconciliación de resultados desconocidos (SCR-PC): solo lectura, tope corto.
        services.AddHttpClient<
            TaxVision.Postmaster.Application.Abstractions.IConnectorsMessageLookup,
            ConnectorsMessageLookupClient
        >(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<ConnectorsClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = TimeSpan.FromSeconds(20);
            }
        );
        // Dueño de cada buzón (DM-02): solo lectura, tope corto.
        services.AddHttpClient<IConnectorsMailboxDirectory, ConnectorsMailboxDirectoryClient>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<ConnectorsClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = TimeSpan.FromSeconds(15);
            }
        );
    }

    private static string NormalizeBaseUrl(string url) => url.EndsWith('/') ? url : url + "/";
}
