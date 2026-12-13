using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Infrastructure.RateLimiting;
using BuildingBlocks.Infrastructure.Security;
using BuildingBlocks.Permissions;
using BuildingBlocks.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Minio;
using TaxVision.Tenant.Application.Abstractions;
using TaxVision.Tenant.Application.Brands.Abstractions;
using TaxVision.Tenant.Application.Compliance.Abstractions;
using TaxVision.Tenant.Application.Platform.Abstractions;
using TaxVision.Tenant.Application.Profiles.Abstractions;
using TaxVision.Tenant.Application.Purge;
using TaxVision.Tenant.Application.RateLimiting.Abstractions;
using TaxVision.Tenant.Application.Team.Abstractions;
using TaxVision.Tenant.Application.Tenants.Abstractions;
using TaxVision.Tenant.Infrastructure.Billing;
using TaxVision.Tenant.Infrastructure.Branding;
using TaxVision.Tenant.Infrastructure.Compliance;
using TaxVision.Tenant.Infrastructure.Onboarding;
using TaxVision.Tenant.Infrastructure.Persistence;
using TaxVision.Tenant.Infrastructure.Persistence.Repositories;
using TaxVision.Tenant.Infrastructure.RateLimiting;
using TaxVision.Tenant.Infrastructure.Retention;
using TaxVision.Tenant.Infrastructure.Scheduling;
using TaxVision.Tenant.Infrastructure.Security;
using TaxVision.Tenant.Infrastructure.Team;

namespace TaxVision.Tenant.Infrastructure;

public static class InfrastructureRegistration
{
    public static IServiceCollection AddTenantInfrastructure(this IServiceCollection services, IConfiguration config)
    {
        services.TryAddSingleton(TimeProvider.System);

        services.AddDbContext<TenantDbContext>(opt => opt.UseSqlServer(config.GetConnectionString("Default")));

        services.AddScoped<IUnitOfWork>(sp => sp.GetRequiredService<TenantDbContext>());
        // V2-F5-L11: participante de la purga de oficinas.
        services.AddScoped<
            BuildingBlocks.Messaging.TenantIntegrationEvents.ITenantPurgeParticipant,
            Purge.TenantTenantPurgeParticipant
        >();

        services.AddScoped<ITenantRepository, TenantRepository>();
        services.AddScoped<ITenantBrandRepository, TenantBrandRepository>();
        services.AddScoped<
            Application.Brands.Abstractions.IOfficeEmailBrandingRepository,
            OfficeEmailBrandingRepository
        >();
        services.AddScoped<IPlatformSettingsRepository, PlatformSettingsRepository>();
        services.AddScoped<ITenantReadService, TenantReadService>();
        services.AddScoped<Application.Tenants.Platform.IPlatformTenantReader, PlatformTenantReader>();
        // V2-F6-L08: oficinas por estado y altas por mes para las métricas comerciales.
        services.AddScoped<Application.Tenants.Platform.IPlatformTenantMetricsReader, PlatformTenantMetricsReader>();

        AddBranding(services, config);
        AddOfficeProfile(services, config);
        AddTeam(services, config);
        AddRetention(services, config);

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

        AddRateLimitTierQuotas(services, config);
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
        // contrato compartido; TenantServiceTokenAcquirer ya lo implementa (ver Branding), solo
        // falta el forwarding.
        services.AddTransient<BuildingBlocks.Infrastructure.Security.IServiceTokenAcquirer>(sp =>
            (BuildingBlocks.Infrastructure.Security.IServiceTokenAcquirer)
                sp.GetRequiredService<ITenantServiceTokenAcquirer>()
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

    /// <summary>Cliente de CloudStorage para el logo del tenant — ver ITenantBrandingCloudStorageClient.</summary>
    private static void AddBranding(IServiceCollection services, IConfiguration config)
    {
        services.AddOptions<ServiceAuthClientOptions>().Bind(config.GetSection(ServiceAuthClientOptions.SectionName));
        services.AddOptions<CloudStorageClientOptions>().Bind(config.GetSection(CloudStorageClientOptions.SectionName));
        services.AddOptions<TenantMinioOptions>().Bind(config.GetSection(TenantMinioOptions.SectionName));

        // Timeout 30s fijo — mismo valor que Postmaster/Correspondence/Connectors ya usan en sus
        // clientes M2M salientes (hardening Fase 13/3), para que una caída de Auth/CloudStorage
        // no cuelgue GetTenantLogo/RemoveTenantLogo hasta el default de 100s de HttpClient.
        services.AddHttpClient<ITenantServiceTokenAcquirer, TenantServiceTokenAcquirer>(
            (sp, http) =>
            {
                var opt =
                    sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<ServiceAuthClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.AuthBaseUrl));
                http.Timeout = TimeSpan.FromSeconds(30);
            }
        );

        // IAM propia de Tenant (taxvision-temp/tenant-branding/*), nunca las credenciales root de
        // CloudStorage — mismo criterio que Signature/Customer (Fase D1).
        services.AddSingleton<IMinioClient>(sp =>
        {
            var opt = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<TenantMinioOptions>>().Value;
            var builder = new MinioClient().WithEndpoint(opt.Endpoint).WithCredentials(opt.AccessKey, opt.SecretKey);
            if (opt.UseTls)
                builder = builder.WithSSL();
            return builder.Build();
        });

        services.AddHttpClient<ITenantBrandingCloudStorageClient, TenantBrandingCloudStorageClient>(
            (sp, http) =>
            {
                var opt =
                    sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<CloudStorageClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = TimeSpan.FromSeconds(30);
            }
        );

        // Fase 18 — mismo AuthBaseUrl que ITenantServiceTokenAcquirer.
        services.AddHttpClient<IAuthInvitationTokenReferenceClient, AuthInvitationTokenReferenceClient>(
            (sp, http) =>
            {
                var opt =
                    sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<ServiceAuthClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.AuthBaseUrl));
                http.Timeout = TimeSpan.FromSeconds(30);
            }
        );
    }

    /// <summary>
    /// Perfil público + cumplimiento de la oficina. El EFIN se cifra con el protector rotativo de
    /// BuildingBlocks (sección "Encryption": MasterKey/MasterKeyVersion y la anterior al rotar); la clave
    /// sale de user-secrets o del entorno, nunca del código. La importación lee Billing por M2M.
    /// </summary>
    private static void AddOfficeProfile(IServiceCollection services, IConfiguration config)
    {
        services.AddScoped<IOfficeProfileRepository, OfficeProfileRepository>();
        services.AddScoped<IOfficeComplianceRepository, OfficeComplianceRepository>();

        services.AddRotatingSecretProtection(config);
        services.AddSingleton<IEfinProtector, EfinProtector>();
        // D-69: al arrancar, los EFIN con la clave anterior pasan a la actual.
        services.AddScoped<EfinReEncryptionStore>();
        services.AddHostedService<EfinReEncryptionJob>();

        // Recordatorio anual del WISP: job diario con lock de Redis entre réplicas.
        services
            .AddOptions<WispReviewReminderOptions>()
            .Bind(config.GetSection(WispReviewReminderOptions.SectionName))
            .Validate(o => o.IsValid(), "Tenant:WispReviewReminders has out-of-range values.")
            .ValidateOnStart();
        services.AddSingleton<IDistributedLockFactory, RedisDistributedLockFactory>();
        services.AddHostedService<WispReviewReminderJob>();

        services.AddOptions<BillingClientOptions>().Bind(config.GetSection(BillingClientOptions.SectionName));
        // La importación pagina todo Billing: mismo timeout de 30 s que los demás clientes M2M, por página.
        services.AddHttpClient<IBillingIssuerProfileClient, BillingIssuerProfileClient>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<BillingClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = TimeSpan.FromSeconds(30);
            }
        );
    }

    /// <summary>
    /// Módulo Team: historial de actividad, su purga diaria (lock de Redis entre réplicas) y la proyección de
    /// asignaciones de Customer para el ABAC, con su reconciliación por M2M de la PlatformTenant.
    /// </summary>
    private static void AddTeam(IServiceCollection services, IConfiguration config)
    {
        services.AddScoped<IActivityEntryRepository, ActivityEntryRepository>();
        services.AddScoped<IWorkspacePreferenceRepository, WorkspacePreferenceRepository>();
        services.AddScoped<ActivityRetentionPurger>();
        services
            .AddOptions<ActivityRetentionOptions>()
            .Bind(config.GetSection(ActivityRetentionOptions.SectionName))
            .Validate(o => o.IsValid(), "Tenant:ActivityRetention has out-of-range values.")
            .ValidateOnStart();
        services.TryAddSingleton<IDistributedLockFactory, RedisDistributedLockFactory>();
        services.AddHostedService<ActivityRetentionJob>();

        services.AddCustomerVisibilityProjection<TenantDbContext>();
        services.AddCustomerVisibilityReconciliation<TenantPlatformTokenProvider>(config);
    }

    /// <summary>
    /// V2-F5-L09/L10: calendario de retención de oficinas cerradas y saga de purga. La purga nace apagada
    /// (Tenant:Purge:Enabled=false): sin ella el job no publica nada.
    /// </summary>
    private static void AddRetention(IServiceCollection services, IConfiguration config)
    {
        services.AddScoped<ITenantRetentionCandidates, TenantRetentionCandidates>();
        services.AddScoped<ITenantPurgeRunRepository, TenantPurgeRunRepository>();
        services
            .AddOptions<TenantPurgeOptions>()
            .Bind(config.GetSection(TenantPurgeOptions.SectionName))
            .Validate(o => o.IsValid(), "Tenant:Purge has out-of-range values.")
            .ValidateOnStart();
        services
            .AddOptions<TenantRetentionOptions>()
            .Bind(config.GetSection(TenantRetentionOptions.SectionName))
            .Validate(o => o.IsValid(), "Tenant:Retention has out-of-range values.")
            .ValidateOnStart();
        services.TryAddSingleton<IDistributedLockFactory, RedisDistributedLockFactory>();
        services.AddHostedService<TenantRetentionJob>();
    }

    private static string NormalizeBaseUrl(string url) => url.EndsWith('/') ? url : url + "/";
}
