using BuildingBlocks.Infrastructure.RateLimiting;
using BuildingBlocks.Infrastructure.Redis;
using BuildingBlocks.Permissions;
using BuildingBlocks.Persistence;
using BuildingBlocks.TenantTimeZones;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Minio;
using StackExchange.Redis;
using TaxVision.Scribe.Application.Abstractions;
using TaxVision.Scribe.Application.EventMappings;
using TaxVision.Scribe.Application.Layouts;
using TaxVision.Scribe.Application.RateLimiting.Abstractions;
using TaxVision.Scribe.Application.Rendering;
using TaxVision.Scribe.Application.Storage;
using TaxVision.Scribe.Application.Templates;
using TaxVision.Scribe.Application.Templates.Seed;
using TaxVision.Scribe.Application.Templates.Storage;
using TaxVision.Scribe.Domain.Templates;
using TaxVision.Scribe.Infrastructure.Persistence;
using TaxVision.Scribe.Infrastructure.Persistence.Repositories;
using TaxVision.Scribe.Infrastructure.Providers.TenantDirectory;
using TaxVision.Scribe.Infrastructure.RateLimiting;
using TaxVision.Scribe.Infrastructure.Rendering;
using TaxVision.Scribe.Infrastructure.Storage;

namespace TaxVision.Scribe.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddScribeInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        var connectionString =
            configuration.GetConnectionString("Default")
            ?? throw new InvalidOperationException("Connection string 'Default' is missing.");

        services.AddDbContext<ScribeDbContext>(options => options.UseSqlServer(connectionString));
        services.AddSingleton<Seed.ISeedLock>(new Seed.SqlSeedLock(connectionString));
        services.AddScoped<IUnitOfWork>(provider => provider.GetRequiredService<ScribeDbContext>());

        // V2-F5-L11: participante de la purga de oficinas.
        services.AddScoped<
            BuildingBlocks.Messaging.TenantIntegrationEvents.ITenantPurgeParticipant,
            Persistence.Purge.ScribeTenantPurgeParticipant
        >();

        services.AddScoped<IEventTemplateMappingRepository, EventTemplateMappingRepository>();
        services.AddScoped<EventTemplateResolver>();

        services.AddScoped<IEmailTemplateRepository, EmailTemplateRepository>();
        services.AddScoped<IEmailLayoutRepository, EmailLayoutRepository>();
        // V2-F8-L13: lecturas de plataforma (sin cuerpo de las plantillas de oficina).
        services.AddScoped<Application.Platform.IScribePlatformReader, Platform.ScribePlatformReader>();
        // SCR-SEC-01: el render lee a través de la política; una clave no sustituible nunca ve la fila de oficina.
        services.AddSingleton(NotificationTemplateSeedSource.CreateKeyPolicy());
        services.AddScoped<PublishedTemplateReader>();
        services.AddScoped<IPublishedTemplateReader>(sp => new ProtectedTemplateReader(
            sp.GetRequiredService<PublishedTemplateReader>(),
            sp.GetRequiredService<TemplateKeyPolicy>()
        ));
        services
            .AddOptions<ScribeRenderingOptions>()
            .Bind(configuration.GetSection(ScribeRenderingOptions.SectionName));
        services.AddScoped<IEmailRenderer, FluidTemplateRenderer>();

        services.AddScoped<ITenantLogoRefRepository, TenantLogoRefRepository>();
        services.AddScoped<ITenantProfileRefRepository, TenantProfileRefRepository>();
        services.AddScoped<ITenantEmailBrandRefRepository, TenantEmailBrandRefRepository>();
        services.AddScoped<ITenantLogoMissingNotificationRepository, TenantLogoMissingNotificationRepository>();
        services.AddScoped<ISystemAssetRefRepository, SystemAssetRefRepository>();
        services.AddScoped<ILogoResolver, LogoResolver>();

        // Preflight de publish (Fase 4.6 + 5): puro, sin estado — singleton.
        services.AddSingleton<TaxVision.Scribe.Application.Templates.Validation.EmailHtmlSafetyValidator>();

        AddRenderCache(services, configuration);
        AddCloudStorageClient(services, configuration);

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
        return services;
    }

    // RateLimit Fase 2 — piezas siempre registradas: el consumer del evento de Subscription
    // (mantiene la proyección al día incluso con el flag apagado) y los lectores concretos. El
    // mapeo a ITenantPlanCodeReader/IPlanRateLimitReader (los que RateLimitQuotaResolver
    // realmente consume) es condicional al flag RateLimit:EnforceTierQuotas — decidido en
    // Program.cs, ANTES de AddTieredRateLimiting(). El forwarding de
    // BuildingBlocks.Infrastructure.Security.IServiceTokenAcquirer ya existe en
    // AddCloudStorageClient (ServiceTokenAcquirer ya implementa ambos contratos).
    private static void AddRateLimitTierQuotas(IServiceCollection services, IConfiguration config)
    {
        services.AddScoped<ITenantPlanCodeProjectionRepository, TenantPlanCodeProjectionRepository>();
        services.AddScoped<EfTenantPlanCodeReader>();
        // Gate de módulo Fase 1 — lector de módulos (la fuente se registra en Program.cs).
        services.AddCachedTenantEntitlementModulesReader<TaxVision.Scribe.Infrastructure.RateLimiting.EfTenantEntitlementModulesReader>();
        services.AddScoped<CachedTenantPlanCodeReader>(sp => new CachedTenantPlanCodeReader(
            sp.GetRequiredService<BuildingBlocks.Caching.ICacheService>(),
            sp.GetRequiredService<EfTenantPlanCodeReader>()
        ));
        services.AddScoped<
            BuildingBlocks.RateLimiting.ITenantPlanCodeCacheInvalidator,
            TenantPlanCodeCacheInvalidator
        >();

        services.AddOptions<SubscriptionClientOptions>().Bind(config.GetSection(SubscriptionClientOptions.SectionName));
        services.AddHttpClient<HttpPlanRateLimitReader>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<SubscriptionClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = TimeSpan.FromSeconds(30);
            }
        );
    }

    /// <summary>L1 (MemoryCache, LRU 1000 entries vía SizeLimit) siempre disponible; L2 (Redis) se degrada a no-op si no hay Redis configurado — mismo criterio que Postmaster.</summary>
    private static void AddRenderCache(IServiceCollection services, IConfiguration configuration)
    {
        services.AddMemoryCache(options => options.SizeLimit = 1000);

        var redisConnectionString = configuration.GetConnectionString("Redis");
        if (!string.IsNullOrWhiteSpace(redisConnectionString))
        {
            services.AddTaxVisionRedis(redisConnectionString);
            services.AddSingleton<ITemplateSourceCache, RedisTemplateSourceCache>();
        }
        else
        {
            services.AddSingleton<ITemplateSourceCache, NoOpTemplateSourceCache>();
        }
    }

    private static void AddCloudStorageClient(IServiceCollection services, IConfiguration configuration)
    {
        services
            .AddOptions<ServiceAuthClientOptions>()
            .Bind(configuration.GetSection(ServiceAuthClientOptions.SectionName));
        services
            .AddOptions<CloudStorageClientOptions>()
            .Bind(configuration.GetSection(CloudStorageClientOptions.SectionName));
        services.AddOptions<ScribeMinioOptions>().Bind(configuration.GetSection(ScribeMinioOptions.SectionName));

        services.AddHttpClient<IServiceTokenAcquirer, ServiceTokenAcquirer>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<ServiceAuthClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.AuthBaseUrl));
            }
        );
        // RateLimit Fase 2 — HttpPlanRateLimitReader (BuildingBlocks.Infrastructure.RateLimiting)
        // depende del contrato compartido; ServiceTokenAcquirer ya lo implementa, solo falta el forwarding.
        services.AddTransient<BuildingBlocks.Infrastructure.Security.IServiceTokenAcquirer>(sp =>
            (BuildingBlocks.Infrastructure.Security.IServiceTokenAcquirer)sp.GetRequiredService<IServiceTokenAcquirer>()
        );

        // Sube directo a MinIO con credenciales propias de Scribe (Fase 5, patrón D1); la lectura
        // sigue via HTTP+M2M (ICloudStorageClient.DownloadTextAsync, ya existente desde Fase 4).
        services.AddSingleton<IMinioClient>(sp =>
        {
            var opt = sp.GetRequiredService<IOptions<ScribeMinioOptions>>().Value;
            var builder = new MinioClient().WithEndpoint(opt.Endpoint).WithCredentials(opt.AccessKey, opt.SecretKey);
            if (opt.UseTls)
                builder = builder.WithSSL();
            return builder.Build();
        });

        services.AddHttpClient<ICloudStorageClient, CloudStorageClient>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<CloudStorageClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = opt.Timeout;
            }
        );

        services.AddScoped<ITemplateStorageService, TemplateStorageService>();
        services
            .AddOptions<FileSaveRejectedOptions>()
            .Bind(configuration.GetSection(FileSaveRejectedOptions.SectionName));

        // Solo lo usa el backfill de arranque; el render lee la proyeccion local.
        services.Configure<TenantClientOptions>(configuration.GetSection(TenantClientOptions.SectionName));
        services.AddHttpClient<ITenantDirectoryClient, TenantDirectoryClient>(http =>
            http.Timeout = TimeSpan.FromSeconds(30)
        );

        // Zona de cada oficina (TenantTimeZones): eventos de Tenant + reconciliación contra su directorio.
        services.AddTenantTimeZoneProjection<ScribeDbContext>();
        services.AddTenantTimeZoneReconciliation<ScribeTenantTimeZoneTokenProvider>(configuration);
    }

    private static string NormalizeBaseUrl(string url) => url.EndsWith('/') ? url : url + "/";
}
