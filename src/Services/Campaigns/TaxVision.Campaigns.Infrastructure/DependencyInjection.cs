using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Infrastructure.Hosting;
using BuildingBlocks.Infrastructure.RateLimiting;
using BuildingBlocks.Infrastructure.Security;
using BuildingBlocks.Permissions;
using BuildingBlocks.Persistence;
using BuildingBlocks.Quotas;
using BuildingBlocks.TenantTimeZones;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TaxVision.Campaigns.Application.Campaigns.Abstractions;
using TaxVision.Campaigns.Application.Contacts.Abstractions;
using TaxVision.Campaigns.Application.Permissions.Abstractions;
using TaxVision.Campaigns.Application.RateLimiting.Abstractions;
using TaxVision.Campaigns.Application.Runs;
using TaxVision.Campaigns.Application.Runs.Abstractions;
using TaxVision.Campaigns.Application.Scheduling.Abstractions;
using TaxVision.Campaigns.Application.Senders.Abstractions;
using TaxVision.Campaigns.Application.Templates.Abstractions;
using TaxVision.Campaigns.Infrastructure.Customers;
using TaxVision.Campaigns.Infrastructure.Jobs;
using TaxVision.Campaigns.Infrastructure.Permissions;
using TaxVision.Campaigns.Infrastructure.Persistence;
using TaxVision.Campaigns.Infrastructure.Persistence.Repositories;
using TaxVision.Campaigns.Infrastructure.RateLimiting;

namespace TaxVision.Campaigns.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddCampaignsInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        var connectionString =
            configuration.GetConnectionString("Default")
            ?? throw new InvalidOperationException("Connection string 'Default' is missing.");

        services.AddDbContext<CampaignsDbContext>(options => options.UseSqlServer(connectionString));
        services.AddScoped<IUnitOfWork>(provider => provider.GetRequiredService<CampaignsDbContext>());
        // V2-F5-L11: participante de la purga de oficinas.
        services.AddScoped<
            BuildingBlocks.Messaging.TenantIntegrationEvents.ITenantPurgeParticipant,
            Purge.CampaignsTenantPurge
        >();
        // PB-07: participante del borrado de un cliente.
        services.AddScoped<
            BuildingBlocks.Messaging.CustomerIntegrationEvents.ICustomerErasureParticipant,
            Purge.CampaignsCustomerErasureParticipant
        >();

        // Idempotency-Key de las escrituras de plataforma (control de canal).
        services.AddScoped<
            Persistence.Idempotency.IAdminIdempotencyStore,
            Persistence.Idempotency.EfAdminIdempotencyStore
        >();
        services.AddScoped<ICampaignRepository, CampaignRepository>();
        services.AddScoped<ICampaignRunRepository, CampaignRunRepository>();
        services.AddScoped<IContactRepository, ContactRepository>();
        services.AddScoped<IContactListRepository, ContactListRepository>();
        services.AddScoped<ISenderProfileRepository, SenderProfileRepository>();
        services.AddScoped<Application.Unsubscribes.IEmailUnsubscribeRepository, EmailUnsubscribeRepository>();
        services.AddScoped<Application.Unsubscribes.IOfficeFooterRefRepository, OfficeFooterRefRepository>();
        services.AddScoped<
            TaxVision.Campaigns.Application.Settings.SmsWindow.ICampaignSmsWindowRepository,
            CampaignSmsWindowRepository
        >();
        services.AddScoped<ICampaignTemplateRepository, CampaignTemplateRepository>();
        services.AddScoped<ICampaignScheduleRepository, CampaignScheduleRepository>();
        services.AddScoped<
            Application.ChannelControl.Abstractions.ICampaignChannelControlRepository,
            CampaignChannelControlRepository
        >();
        services.AddCampaignRunOrchestration();

        // Audiencia desde Customer (M2M): cliente HTTP al endpoint interno del directorio de clientes.
        services
            .AddOptions<CustomerServiceOptions>()
            .Bind(configuration.GetSection(CustomerServiceOptions.SectionName));
        services.AddHttpClient<ICustomerAudienceClient, CustomerAudienceClient>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<CustomerServiceOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = TimeSpan.FromSeconds(15);
            }
        );

        // PD1: alcanzabilidad de Push e In-App en Notification (M2M) y caché de 60 s de la vista previa.
        services
            .AddOptions<Notifications.NotificationServiceOptions>()
            .Bind(configuration.GetSection(Notifications.NotificationServiceOptions.SectionName));
        services.AddHttpClient<ICampaignReachabilityClient, Notifications.CampaignReachabilityClient>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<Notifications.NotificationServiceOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = TimeSpan.FromSeconds(15);
            }
        );
        services.AddScoped<IAudiencePreviewCache, Runs.MemoryAudiencePreviewCache>();

        // Etapa C — provisión de clientes al importar contactos (on-behalf-of): reenvía el bearer del
        // usuario (que el controller lee de la petición y pasa en el comando) a POST /customers.
        services.AddHttpClient<ICustomerDirectoryClient, CustomerDirectoryClient>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<CustomerServiceOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = TimeSpan.FromSeconds(15);
            }
        );

        // PB-13: correo y teléfono del cliente del portal, con su propio bearer (GET /customers/me/contact).
        services.AddHttpClient<Application.Portal.IPortalCustomerContactClient, PortalCustomerContactClient>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<CustomerServiceOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = TimeSpan.FromSeconds(15);
            }
        );

        // F4 — PEP money-OUT: autoriza el cobro de cada run contra el Wallet antes del fan-out
        // (on-behalf-of el bearer del usuario; o M2M del tenant en el scheduler). Endpoint interno
        // POST /internal/wallet/authorizations (contenedor-a-contenedor, no por el Gateway).
        services
            .AddOptions<Wallet.WalletServiceOptions>()
            .Bind(configuration.GetSection(Wallet.WalletServiceOptions.SectionName));
        services.AddHttpClient<Application.Runs.Abstractions.IWalletSpendClient, Wallet.WalletSpendClient>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<Wallet.WalletServiceOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = TimeSpan.FromSeconds(15);
            }
        );

        services.AddHttpClient<Application.Runs.Abstractions.IWalletRefundClient, Wallet.WalletRefundClient>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<Wallet.WalletServiceOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = TimeSpan.FromSeconds(15);
            }
        );

        // P2 — visibilidad por-cliente (kit compartido BuildingBlocks.CustomerVisibility): store de la
        // proyección sobre CampaignsDbContext + reconciliación (siembra desde Customer con el token M2M de la
        // PlatformTenant) + flag (default OFF) + lector de asignaciones para acotar la audiencia "Clients".
        // El consumer del snapshot se engancha en Program.cs.
        services.AddCustomerVisibilityProjection<CampaignsDbContext>();
        services.AddCustomerVisibilityReconciliation<Reconciliation.CampaignsPlatformTokenProvider>(configuration);
        services
            .AddOptions<Application.Runs.Audience.CampaignsVisibilityOptions>()
            .Bind(configuration.GetSection(Application.Runs.Audience.CampaignsVisibilityOptions.SectionName));
        services.AddScoped<ICampaignCustomerAssignmentReader, CampaignCustomerAssignmentReader>();

        // F1-04 (CA-04): pruebas de consentimiento y política de plataforma (prueba de SMS y franjas legales).
        services.AddScoped<Application.Consent.Abstractions.IMarketingConsentRepository, MarketingConsentRepository>();
        services.AddScoped<
            Application.Consent.Abstractions.IMarketingConsentPolicyRepository,
            MarketingConsentPolicyRepository
        >();

        // Política de Push e In-App en la base (interruptores de canal y límites; PlatformAdmin la cambia sin
        // redesplegar), leída con caché corta.
        services.AddMemoryCache();
        services.AddScoped<
            Application.FreeChannels.Abstractions.IFreeChannelPolicyRepository,
            FreeChannelPolicyRepository
        >();
        services.AddScoped<
            Application.FreeChannels.Abstractions.IFreeChannelLimitsReader,
            FreeChannels.CachedFreeChannelLimitsReader
        >();
        // Al arrancar, Subscription recibe el modo vigente de los cupos de Push e In-App.
        services.AddQuotaModeAnnouncer<Application.FreeChannels.FreeChannelQuotaModeSource>();

        // PB2: cuotas de Push e In-App en el libro común y sus valores desde la foto de derechos proyectada.
        services.AddQuotaLedger<CampaignsDbContext>();
        services
            .AddOptions<Application.FreeChannels.FreeChannelQuotaOptions>()
            .Bind(configuration.GetSection(Application.FreeChannels.FreeChannelQuotaOptions.SectionName));
        services.AddScoped<
            Application.FreeChannels.Abstractions.IFreeChannelQuotaUsageReader,
            FreeChannels.EfFreeChannelQuotaUsageReader
        >();
        services.AddScoped<
            Application.FreeChannels.Abstractions.IFreeChannelEntitlementsReader,
            FreeChannels.EfFreeChannelEntitlementsReader
        >();

        // Scheduler durable (SendMode Scheduled/Recurring): lease-based claim + fan-out por disparo.
        services
            .AddOptions<Application.Scheduling.CampaignSchedulerOptions>()
            .Bind(configuration.GetSection(Application.Scheduling.CampaignSchedulerOptions.SectionName));
        services.AddHostedService<CampaignSchedulerService>();

        // Barrido de runs que no cierran (apagado por defecto, ver CampaignRunSweepOptions.Enabled).
        services
            .AddOptions<CampaignRunSweepOptions>()
            .Bind(configuration.GetSection(CampaignRunSweepOptions.SectionName));
        services.AddHostedService<CampaignRunSweepJob>();

        // D-79: borra la prueba de consentimiento de oficinas purgadas al vencer su plazo (empieza en simulación).
        services
            .AddOptions<MarketingConsentProofRetentionOptions>()
            .Bind(configuration.GetSection(MarketingConsentProofRetentionOptions.SectionName));
        services.AddHostedService<MarketingConsentProofRetentionJob>();

        AddRbacProjection(services, configuration);
        AddRateLimitTierQuotas(services, configuration);

        // Zona de cada oficina: eventos de Tenant + reconciliación contra su directorio.
        services.AddTenantTimeZoneProjection<CampaignsDbContext>();
        // Guard de las rutas de plataforma con {tenantId}: existe la oficina en la proyección local.
        services.AddTenantProjectionRouteDirectory<CampaignsDbContext>();
        services.AddTenantTimeZoneReconciliation<Reconciliation.CampaignsTenantTimeZoneTokenProvider>(configuration);
        services.AddScoped<
            TaxVision.Campaigns.Application.Scheduling.Abstractions.IOfficeTimeZone,
            TimeZones.OfficeTimeZone
        >();

        return services;
    }

    /// <summary>
    /// Rate limiting tier-aware (paridad con el resto del monorepo) + gate de módulo. Proyección local
    /// de PlanCode/módulos habilitados (mantenida por <c>TenantPlanCodeProjectionConsumer</c> desde
    /// <c>TenantEntitlementsChangedIntegrationEvent</c> de Subscription) + el catálogo de PlanRateLimits
    /// que <c>HttpPlanRateLimitReader</c> lee de Subscription por M2M. Reusa el <c>IServiceTokenAcquirer</c>
    /// ya registrado en <see cref="AddRbacProjection"/> (su ServiceOnly no exige scope). Los lectores
    /// reales solo se enchufan si <c>RateLimit:EnforceTierQuotas</c> está activo (ver Program.cs).
    /// </summary>
    private static void AddRateLimitTierQuotas(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<ITenantPlanCodeProjectionRepository, TenantPlanCodeProjectionRepository>();
        services.AddScoped<EfTenantPlanCodeReader>();
        // Gate de módulo — lector de módulos habilitados (fuente ITenantModuleEntitlementsSource en Program.cs).
        services.AddCachedTenantEntitlementModulesReader<EfTenantEntitlementModulesReader>();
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

    /// <summary>
    /// RBAC (proyección local de permisos, patrón Notes): consumers de Auth
    /// (<c>UserRolesChanged</c>/<c>RolePermissionsChanged</c>) mantienen la proyección; el reader la
    /// consulta desde <c>ProjectionPermissionsSource</c>. Pull-recovery (Opción B): ante un miss local
    /// se recupera el snapshot desde Auth por M2M (cold-start sin re-disparar backfill).
    /// </summary>
    private static void AddRbacProjection(IServiceCollection services, IConfiguration configuration)
    {
        // Una sola instancia scoped sirve el puerto rico (consumers) y el angosto (BuildingBlocks reader).
        services.AddScoped<UserPermissionsProjectionRepository>();
        services.AddScoped<IUserPermissionsProjectionRepository>(p =>
            p.GetRequiredService<UserPermissionsProjectionRepository>()
        );
        services.AddScoped<IUserPermissionsProjectionReader>(p =>
            p.GetRequiredService<UserPermissionsProjectionRepository>()
        );
        services.AddScoped<IRolePermissionsProjectionRepository, RolePermissionsProjectionRepository>();

        // Pull-recovery: writer local + cliente HTTP al snapshot de Auth (M2M via IServiceTokenAcquirer).
        services.AddScoped<IUserPermissionsProjectionWriter, PermissionsProjectionWriter>();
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
        services.AddHttpClient<
            Application.Runs.Abstractions.IRegisteredOfficeNameClient,
            Offices.RegisteredOfficeNameClient
        >(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<ServiceAuthClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.AuthBaseUrl));
                http.Timeout = TimeSpan.FromSeconds(5);
            }
        );
        services.AddHttpClient<IPermissionsSnapshotClient, PermissionsSnapshotClient>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<ServiceAuthClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.AuthBaseUrl));
                http.Timeout = TimeSpan.FromSeconds(15);
            }
        );
    }

    private static string NormalizeBaseUrl(string url) => url.EndsWith('/') ? url : url + "/";
}
