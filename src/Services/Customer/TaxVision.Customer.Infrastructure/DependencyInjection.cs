using BuildingBlocks.Imaging;
using BuildingBlocks.Infrastructure.RateLimiting;
using BuildingBlocks.Infrastructure.Security;
using BuildingBlocks.Permissions;
using BuildingBlocks.Persistence;
using BuildingBlocks.RateLimiting;
using BuildingBlocks.TenantTimeZones;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Minio;
using TaxVision.Customer.Application.Abstractions;
using TaxVision.Customer.Application.Imports.Configuration;
using TaxVision.Customer.Application.RateLimiting.Abstractions;
using TaxVision.Customer.Infrastructure.Avatars;
using TaxVision.Customer.Infrastructure.Employees;
using TaxVision.Customer.Infrastructure.Imports;
using TaxVision.Customer.Infrastructure.Permissions;
using TaxVision.Customer.Infrastructure.Persistence;
using TaxVision.Customer.Infrastructure.Persistence.Repositories;
using TaxVision.Customer.Infrastructure.Portal;
using TaxVision.Customer.Infrastructure.RateLimiting;
using TaxVision.Customer.Infrastructure.Security;

namespace TaxVision.Customer.Infrastructure;

public static class InfrastructureRegistration
{
    public static IServiceCollection AddCustomerInfrastructure(this IServiceCollection services, IConfiguration config)
    {
        services.AddDbContext<CustomerDbContext>(opt => opt.UseSqlServer(config.GetConnectionString("Default")));

        // ---- Parametros configurables de importacion (seccion "CustomerImport") ----
        // Enlazado con IOptionsMonitor para permitir cambios en caliente desde una futura
        // interfaz de administracion (config global del SaaS o por tenant).
        services
            .AddOptions<CustomerImportOptions>()
            .Bind(config.GetSection(CustomerImportOptions.SectionName))
            .Validate(o => o.MaxFileBytes > 0, "CustomerImport:MaxFileBytes must be greater than zero.");

        services.AddScoped<IUnitOfWork>(sp => sp.GetRequiredService<CustomerDbContext>());
        // V2-F5-L11: participante de la purga de oficinas cerradas.
        services.AddScoped<
            BuildingBlocks.Messaging.TenantIntegrationEvents.ITenantPurgeParticipant,
            Purge.CustomerTenantPurgeParticipant
        >();

        services.AddScoped<ICustomerRepository, CustomerRepository>();
        // PB-07: "Delete client" y la bandeja de solicitudes de privacidad.
        services.AddScoped<ICustomerErasureStore, Erasure.CustomerErasureStore>();
        services.AddScoped<IPrivacyRequestRepository, Erasure.PrivacyRequestRepository>();
        // PB-14: revisión mensual de clientes archivados sin actividad (solo avisa).
        services.AddScoped<IArchivedClientReviewStore, Erasure.ArchivedClientReviewStore>();
        services.AddHostedService<Erasure.ArchivedClientReviewJob>();
        services.AddScoped<ICustomerReadService, CustomerReadService>();
        services.AddScoped<ICustomerWorkReadService, CustomerWorkReadService>();
        services.AddScoped<ICustomerAuditWriter, CustomerAuditWriter>();
        services.AddScoped<ITenantEmployeeDirectoryRepository, TenantEmployeeDirectoryRepository>();
        // V2-F5-L06 y DV2-23b: lecturas de la consola y CSV del directorio.
        services.AddScoped<
            TaxVision.Customer.Application.Platform.ICustomerPlatformReadService,
            CustomerPlatformReadService
        >();
        services.AddScoped<ICustomerDirectoryExportReader, CustomerDirectoryExportReader>();
        // CP-08 (D-45): exportación cifrada con los identificadores fiscales completos.
        services.AddScoped<ITaxIdentifierCipherReader, Exports.TaxIdentifierCipherReader>();
        services.AddSingleton<IProtectedCsvArchive, Exports.AesZipCsvArchive>();
        services.AddSingleton<IFullTaxIdExportStore, Exports.RedisFullTaxIdExportStore>();

        services.AddSingleton<ISensitiveDataProtector, AesGcmSensitiveDataProtector>();

        // B-9/X-9 — gestión y rotación de clave fiscal: primitiva de re-cifrado, store, job de arranque que
        // re-cifra los perfiles fiscales fuera de la versión actual, censo periódico, gauge y health check.
        services.AddScoped<TaxVision.Customer.Application.Customers.FiscalProfiles.SensitiveDataReEncryptor>();
        services.AddScoped<
            TaxVision.Customer.Application.Customers.FiscalProfiles.ICustomerFiscalCiphertextStore,
            CustomerFiscalReEncryptionStore
        >();
        services.AddSingleton<TaxVision.Customer.Infrastructure.Observability.CustomerFiscalMetrics>();
        services.AddHostedService<CustomerFiscalReEncryptionJob>();
        services.AddHostedService<CustomerFiscalKeyVersionJob>();
        // El health check se expone en Program.cs (AddHealthChecks vive en el ensamblado Api); aquí solo
        // se registra la instancia que ese check resuelve.
        services.AddSingleton<CustomerFiscalKeyVersionsHealthCheck>();

        // Comandos de formularios de cliente: payload cifrado con la clave compartida y lock de alta por email.
        services.AddProtectedPayloadProtection(config);
        services.AddScoped<ICustomerCreationLock, SqlCustomerCreationLock>();

        // ---- Imports (bulk) ----
        services.AddScoped<ICustomerImportRepository, CustomerImportRepository>();
        services.AddScoped<ICustomerImportReadService, CustomerImportReadService>();
        services.AddScoped<ICustomerDuplicateDetector, SqlServerCustomerDuplicateDetector>();
        services.AddScoped<ICustomerImportIdentifierRegistry, SqlServerCustomerImportIdentifierRegistry>();
        services.AddScoped<ICatalogResolver, SqlServerCatalogResolver>();
        services.AddScoped<CsvCustomerImportReader>();
        services.AddScoped<XlsxCustomerImportReader>();
        services.AddScoped<ICustomerImportReaderFactory, CustomerImportReaderFactory>();
        services.AddScoped<ICustomerImportXlsxTemplate, XlsxCustomerImportTemplate>();
        // BB-3: el cierre de la importación (Completed/Failed) y su aviso van en la misma transacción.
        services.AddSingleton<ITransactionalUnitRunner, CustomerTransactionalUnitRunner>();

        // Archivo de import en CloudStorage (reemplaza CustomerImportFiles/IImportFileStore) —
        // sube directo a MinIO con credenciales propias; descarga/borrado via HTTP+M2M.
        services.AddOptions<ServiceAuthClientOptions>().Bind(config.GetSection(ServiceAuthClientOptions.SectionName));
        services
            .AddOptions<EmployeeDirectoryReconciliationOptions>()
            .Bind(config.GetSection(EmployeeDirectoryReconciliationOptions.SectionName));
        services.AddOptions<CloudStorageClientOptions>().Bind(config.GetSection(CloudStorageClientOptions.SectionName));
        services.AddOptions<CustomerMinioOptions>().Bind(config.GetSection(CustomerMinioOptions.SectionName));

        services.AddHttpClient<IServiceTokenAcquirer, ServiceTokenAcquirer>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<ServiceAuthClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.AuthBaseUrl));
            }
        );

        services.AddSingleton<IMinioClient>(sp =>
        {
            var opt = sp.GetRequiredService<IOptions<CustomerMinioOptions>>().Value;
            var builder = new MinioClient().WithEndpoint(opt.Endpoint).WithCredentials(opt.AccessKey, opt.SecretKey);
            if (opt.UseTls)
                builder = builder.WithSSL();
            return builder.Build();
        });

        // PB-07: legal holds y declaraciones firmadas, antes de "Delete client".
        services
            .AddOptions<Erasure.SignatureClientOptions>()
            .Bind(config.GetSection(Erasure.SignatureClientOptions.SectionName));
        services.AddHttpClient(
            Erasure.CustomerErasureHoldsClient.CloudStorageClientName,
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<CloudStorageClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = TimeSpan.FromSeconds(10);
            }
        );
        services.AddHttpClient(
            Erasure.CustomerErasureHoldsClient.SignatureClientName,
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<Erasure.SignatureClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = TimeSpan.FromSeconds(10);
            }
        );
        services.AddScoped<ICustomerErasureHoldsClient, Erasure.CustomerErasureHoldsClient>();

        services.AddHttpClient<ICustomerImportCloudStorageClient, CustomerImportCloudStorageClient>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<CloudStorageClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
            }
        );

        // ---- Foto de perfil del cliente (F3) ----
        // Normalizador con los límites por defecto (5 MB, 512 px WebP); misma cuenta MinIO que el import.
        services.AddAvatarImageNormalizer();
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<ICustomerAvatarStorage, MinioCustomerAvatarStorage>();
        services.AddScoped<CustomerAvatarPendingSweeper>();
        services.AddHostedService<CustomerAvatarPendingSweepJob>();

        // Cleanup diario (jobs > N dias). Runs como BackgroundService.
        // TODO: cuando exista RealTime Service, agregar SignalR push para notificar completado.
        services.AddHostedService<CustomerImportCleanupHostedService>();

        // Imports sin avance (mensaje perdido, proceso caído): se reencolan para retomarse; tras varios, fallan.
        services
            .AddOptions<CustomerImportRecoveryOptions>()
            .Bind(config.GetSection(CustomerImportRecoveryOptions.SectionName));
        services.AddScoped<ICustomerImportRecoveryStore, CustomerImportRecoveryStore>();
        services.AddHostedService<CustomerImportRecoveryHostedService>();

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

        // RateLimit Fase 6 (piloto Customer) — piezas siempre registradas: el consumer del
        // evento de Subscription (mantiene la proyección al día incluso con el flag apagado, así
        // no hay que esperar backfill cuando se lo prenda) y los lectores concretos. El mapeo a
        // ITenantPlanCodeReader/IPlanRateLimitReader (los que RateLimitQuotaResolver realmente
        // consume) es condicional al flag RateLimit:EnforceTierQuotas — decidido en Program.cs,
        // ANTES de AddTieredRateLimiting() (TryAddSingleton respeta el primero que gane).
        services.AddScoped<ITenantPlanCodeProjectionRepository, TenantPlanCodeProjectionRepository>();
        services.AddScoped<EfTenantPlanCodeReader>();

        // Gate de módulo Fase 1 — lector de módulos de la misma proyección (la fuente se registra en Program.cs).
        services.AddCachedTenantEntitlementModulesReader<TaxVision.Customer.Infrastructure.RateLimiting.EfTenantEntitlementModulesReader>();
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

        AddPermissionsPullRecovery(services);

        // Zona de cada oficina: eventos de Tenant + reconciliación contra su directorio.
        services.AddTenantTimeZoneProjection<CustomerDbContext>();
        services.AddTenantTimeZoneReconciliation<Reconciliation.CustomerTenantTimeZoneTokenProvider>(config);
        services.AddScoped<TaxVision.Customer.Application.Abstractions.IOfficeTimeZone, TimeZones.OfficeTimeZone>();

        return services;
    }

    // H-04 — recuperación pull bajo demanda de permisos. Cuando ProjectionPermissionsSource
    // (BuildingBlocks.Web) no encuentra la fila local, pregunta a Auth en vez de negar sin más:
    // evento perdido, backfill pendiente o usuario recién creado dejan de ser un 403 permanente.
    // Reutiliza el IServiceTokenAcquirer y el ServiceAuthClientOptions que ya apuntan a Auth.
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

        // Directorio de empleados: reconciliación periódica con el staff de Auth (usuarios anteriores a la
        // proyección y eventos perdidos). Solo token de servicio de PlatformTenant.
        services.AddScoped<ITenantEmployeeDirectoryReconciliationRepository, TenantEmployeeDirectoryRepository>();
        services.AddHttpClient<IAuthStaffDirectoryClient, AuthStaffDirectoryClient>(
            (sp, http) =>
            {
                var options = sp.GetRequiredService<IOptions<ServiceAuthClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(options.AuthBaseUrl));
                http.Timeout = TimeSpan.FromSeconds(30);
            }
        );
        services.AddHostedService<EmployeeDirectoryReconciliationJob>();

        // SR-03: el Api lo reemplaza por el lector del bearer de la petición; fuera de HTTP no hay token.
        services.TryAddSingleton<IActorAccessTokenReader, NoActorAccessToken>();
        // DV2-23b: nombres del staff para el CSV del directorio, con el token del actor.
        services.AddHttpClient<IStaffNameDirectory, AuthStaffNameDirectory>(
            (sp, http) =>
            {
                var options = sp.GetRequiredService<IOptions<ServiceAuthClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(options.AuthBaseUrl));
                http.Timeout = TimeSpan.FromSeconds(15);
            }
        );
        // Acceso al portal de un cliente: Auth crea/reenvía la invitación y devuelve el desenlace.
        services.AddHttpClient<ICustomerPortalAccessClient, CustomerPortalAccessClient>(
            (sp, http) =>
            {
                var options = sp.GetRequiredService<IOptions<ServiceAuthClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(options.AuthBaseUrl));
                http.Timeout = TimeSpan.FromSeconds(15);
            }
        );
        // Sesiones del portal del cliente: el mismo cliente HTTP hacia Auth.
        services.AddTransient<ICustomerPortalSessionsClient>(sp =>
            (CustomerPortalAccessClient)sp.GetRequiredService<ICustomerPortalAccessClient>()
        );
        services.AddTransient<ICustomerPortalCredentialsClient>(sp =>
            (CustomerPortalAccessClient)sp.GetRequiredService<ICustomerPortalAccessClient>()
        );
    }

    private static string NormalizeBaseUrl(string url) => url.EndsWith('/') ? url : url + "/";
}
