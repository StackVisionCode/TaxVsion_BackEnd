using BuildingBlocks.Infrastructure.RateLimiting;
using BuildingBlocks.Infrastructure.Security;
using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.TenantTimeZones;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Minio;
using TaxVision.Documents.Application.Abstractions;
using TaxVision.Documents.Application.Generations;
using TaxVision.Documents.Application.RateLimiting.Abstractions;
using TaxVision.Documents.Infrastructure.Branding;
using TaxVision.Documents.Infrastructure.Observability;
using TaxVision.Documents.Infrastructure.Permissions;
using TaxVision.Documents.Infrastructure.Persistence;
using TaxVision.Documents.Infrastructure.Persistence.Repositories;
using TaxVision.Documents.Infrastructure.PlatformIssuer;
using TaxVision.Documents.Infrastructure.Purge;
using TaxVision.Documents.Infrastructure.RateLimiting;
using TaxVision.Documents.Infrastructure.Rendering;
using TaxVision.Documents.Infrastructure.Storage;

namespace TaxVision.Documents.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddDocumentsInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        var connectionString =
            configuration.GetConnectionString("Default")
            ?? throw new InvalidOperationException("Connection string 'Default' is missing.");

        services.AddDbContext<DocumentsDbContext>(options => options.UseSqlServer(connectionString));
        services.AddScoped<IUnitOfWork>(provider => provider.GetRequiredService<DocumentsDbContext>());
        services.AddScoped<ITenantPurgeParticipant, DocumentsTenantPurgeParticipant>();
        services.AddScoped<
            BuildingBlocks.Messaging.CustomerIntegrationEvents.ICustomerErasureParticipant,
            DocumentsCustomerErasureParticipant
        >();
        services.AddScoped<IDocumentGenerationRepository, DocumentGenerationRepository>();
        services.AddScoped<IDocumentBrandingRepository, DocumentBrandingRepository>();
        services.AddScoped<ITenantLogoRefRepository, TenantLogoRefRepository>();
        services.AddScoped<IOfficeLanguageRefRepository, OfficeLanguageRefRepository>();

        // Logo del tenant en el PDF: proyección local (TenantLogoRef, alimentada por eventos de Tenant)
        // + bajada on-demand de bytes desde CloudStorage vía M2M presignado. Best-effort (sin logo si falla).
        services
            .AddOptions<CloudStorageClientOptions>()
            .Bind(configuration.GetSection(CloudStorageClientOptions.SectionName));
        services.AddHttpClient<ITenantLogoResolver, CloudStorageTenantLogoResolver>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<CloudStorageClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = TimeSpan.FromSeconds(30);
            }
        );

        // RBAC Fase 7 — proyección local de permisos. El repo de usuario se resuelve bajo dos puertos
        // (la MISMA instancia scoped): el rico para los consumers y el angosto que consulta
        // ProjectionPermissionsSource (BuildingBlocks.Permissions.IUserPermissionsProjectionReader).
        services.AddScoped<AuthzUserPermissionsProjectionRepository>();
        services.AddScoped<IAuthzUserPermissionsProjectionRepository>(sp =>
            sp.GetRequiredService<AuthzUserPermissionsProjectionRepository>()
        );
        services.AddScoped<BuildingBlocks.Permissions.IUserPermissionsProjectionReader>(sp =>
            sp.GetRequiredService<AuthzUserPermissionsProjectionRepository>()
        );
        services.AddScoped<IAuthzRolePermissionsProjectionRepository, AuthzRolePermissionsProjectionRepository>();

        // RBAC Fase 7 — Opción B (recuperación pull bajo demanda). Sin estos dos, ProjectionPermissionsSource
        // trata un miss local como definitivo y Documents queda fail-closed para todo usuario cuyo
        // UserRolesChangedIntegrationEvent nunca llegó acá (p.ej. el servicio estaba caído durante el broadcast
        // de Auth): la proyección solo la alimentan esos eventos, así que un miss se volvía 403 permanente
        // (visto en vivo: Tenant Admin con el permiso en Auth pero 403 en GET /documents/branding). Reusa el
        // IServiceTokenAcquirer (documents-worker, audiencia TaxVision.Services) que ya exige el endpoint
        // interno ServiceOnly de Auth — no hace falta un proveedor de tokens nuevo.
        services.AddScoped<BuildingBlocks.Permissions.IUserPermissionsProjectionWriter, PermissionsProjectionWriter>();
        services.AddHttpClient<BuildingBlocks.Permissions.IPermissionsSnapshotClient, PermissionsSnapshotClient>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<ServiceAuthClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.AuthBaseUrl));
                http.Timeout = TimeSpan.FromSeconds(15);
            }
        );

        services.AddScoped<IDocumentTemplateRenderer, TemplateDocumentRenderer>();
        services.AddSingleton<IHtmlToPdfConverter, PlaywrightHtmlToPdfConverter>();
        services.AddSingleton<IPdfPageCounter, PdfSharpPageCounter>();
        services.AddSingleton<IQrCodeGenerator, QrCoderQrGenerator>();
        services.AddScoped<IDocumentStorageClient, DocumentStorageClient>();

        // P-11 — Submission Summary: Documents descifra el ProtectedPayload del snapshot (clave de
        // plataforma compartida; IRotatingSecretProtector soporta la clave anterior para rotar).
        services.AddProtectedPayloadProtection(configuration);
        services.AddSingleton<TimeProvider>(TimeProvider.System);
        services.AddSingleton<DocumentsMetrics>();

        // PayFlow (Fase 10) — datos fijos del emisor plataforma para el recibo de onboarding.
        services.AddSingleton<IPlatformIssuerProvider, PlatformIssuerProvider>();

        services.AddOptions<DocumentsPdfOptions>().Bind(configuration.GetSection(DocumentsPdfOptions.SectionName));
        services.AddOptions<DocumentsMinioOptions>().Bind(configuration.GetSection(DocumentsMinioOptions.SectionName));
        services.AddOptions<PlatformIssuerOptions>().Bind(configuration.GetSection(PlatformIssuerOptions.SectionName));
        services
            .AddOptions<GenerationRetryOptions>()
            .Bind(configuration.GetSection(GenerationRetryOptions.SectionName));

        // Cliente MinIO propio de Documents — credenciales scoped (IAM documents-source), nunca las root
        // de CloudStorage. Solo para el PUT del archivo generado al bucket temporal.
        services.AddSingleton<IMinioClient>(sp =>
        {
            var opt = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<DocumentsMinioOptions>>().Value;
            var minio = new MinioClient().WithEndpoint(opt.Endpoint).WithCredentials(opt.AccessKey, opt.SecretKey);
            if (opt.UseTls)
                minio = minio.WithSSL();
            return minio.Build();
        });

        AddRateLimitTierQuotas(services, configuration);

        // Zona de cada oficina: eventos de Tenant + reconciliación contra su directorio.
        services.AddTenantTimeZoneProjection<DocumentsDbContext>();
        services.AddTenantTimeZoneReconciliation<Reconciliation.DocumentsTenantTimeZoneTokenProvider>(configuration);
        services.AddScoped<IOfficeTimeZone, TimeZones.OfficeTimeZone>();

        return services;
    }

    // RateLimit Fase 2 — piezas siempre registradas: el consumer del evento de Subscription
    // (TenantPlanCodeProjectionConsumer, mantiene la proyección al día incluso con el flag
    // apagado) y los lectores concretos de la proyección local. El mapeo a
    // BuildingBlocks.RateLimiting.ITenantPlanCodeReader/IPlanRateLimitReader que
    // RateLimitQuotaResolver realmente consume vive en Program.cs, condicional al flag
    // RateLimit:EnforceTierQuotas.
    //
    // Auditoria RateLimit hallazgo #2 — Documents nunca tuvo un IServiceTokenAcquirer M2M
    // propio (es un servicio de recursos al que los demás llaman, no un llamador); se agrega
    // uno dedicado solo para que HttpPlanRateLimitReader pueda leer el catálogo de
    // Subscription (ver RateLimiting/ServiceTokenAcquirer.cs), cerrando el gap documentado en
    // Fase 2 — ya no cae a NullPlanRateLimitReader.
    private static void AddRateLimitTierQuotas(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<ITenantPlanCodeProjectionRepository, TenantPlanCodeProjectionRepository>();
        services.AddScoped<EfTenantPlanCodeReader>();
        // Gate de módulo Fase 1 — lector de módulos (la fuente se registra en Program.cs).
        services.AddCachedTenantEntitlementModulesReader<TaxVision.Documents.Infrastructure.RateLimiting.EfTenantEntitlementModulesReader>();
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

    private static string NormalizeBaseUrl(string url) => url.EndsWith('/') ? url : url + "/";
}
