using Amazon.S3;
using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Infrastructure.Hosting;
using BuildingBlocks.Infrastructure.RateLimiting;
using BuildingBlocks.Infrastructure.Security;
using BuildingBlocks.Permissions;
using BuildingBlocks.Persistence;
using BuildingBlocks.TenantTimeZones;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Options;
using Minio;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Configuration;
using TaxVision.CloudStorage.Application.Exports;
using TaxVision.CloudStorage.Application.Files.Avatars;
using TaxVision.CloudStorage.Application.Files.SignedDocuments;
using TaxVision.CloudStorage.Application.Folders;
using TaxVision.CloudStorage.Application.Library;
using TaxVision.CloudStorage.Application.Moderation;
using TaxVision.CloudStorage.Application.Platform;
using TaxVision.CloudStorage.Application.Platform.Providers;
using TaxVision.CloudStorage.Application.Providers;
using TaxVision.CloudStorage.Application.Quotas;
using TaxVision.CloudStorage.Application.RateLimiting.Abstractions;
using TaxVision.CloudStorage.Infrastructure.Library;
using TaxVision.CloudStorage.Infrastructure.Permissions;
using TaxVision.CloudStorage.Infrastructure.Persistence;
using TaxVision.CloudStorage.Infrastructure.Persistence.Queries;
using TaxVision.CloudStorage.Infrastructure.Persistence.Repositories;
using TaxVision.CloudStorage.Infrastructure.RateLimiting;
using TaxVision.CloudStorage.Infrastructure.Reconciliation;
using TaxVision.CloudStorage.Infrastructure.Security;
using TaxVision.CloudStorage.Infrastructure.Storage;
using TaxVision.CloudStorage.Infrastructure.Storage.ProviderApps;
using TaxVision.CloudStorage.Infrastructure.Time;
using TaxVision.CloudStorage.Infrastructure.TimeZones;

namespace TaxVision.CloudStorage.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddCloudStorageInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        // Inv. 08 F3: al arrancar, Subscription recibe el modo (fijo) del cupo vendible.
        services.AddFixedQuotaModes(Quotas.CloudStorageQuotaModes.Current);
        var connectionString =
            configuration.GetConnectionString("Default")
            ?? throw new InvalidOperationException("Connection string 'Default' is missing.");

        services.AddDbContext<CloudStorageDbContext>(options => options.UseSqlServer(connectionString));
        services.AddScoped<IUnitOfWork>(provider => provider.GetRequiredService<CloudStorageDbContext>());
        services.AddScoped<
            BuildingBlocks.Messaging.TenantIntegrationEvents.ITenantPurgeParticipant,
            Purge.CloudStorageTenantPurgeParticipant
        >();
        // PB-07: "Delete client" y lo que lo impide (legal hold).
        services.AddScoped<
            BuildingBlocks.Messaging.CustomerIntegrationEvents.ICustomerErasureParticipant,
            Purge.CloudStorageCustomerErasureParticipant
        >();
        services.AddScoped<Application.Purge.ICustomerErasureHoldsReader, Purge.CustomerErasureHoldsReader>();
        services.AddScoped<IFileObjectRepository, FileObjectRepository>();
        services.AddScoped<ILibraryReadRepository, LibraryReadRepository>();
        // Resúmenes del dashboard: widget Documents y desglose de uso del widget Storage.
        services.AddScoped<IFileSummaryReader, FileSummaryReader>();
        services.AddScoped<IStorageBreakdownReader, StorageBreakdownReader>();
        // Exportación de todos los archivos de la oficina (salida de la oficina).
        services.AddScoped<IOfficeFilesExportReader, OfficeFilesExportReader>();
        // Enlace de descarga de un solo uso del ZIP de la oficina (Redis).
        services.AddSingleton<
            Application.Exports.IOfficeFilesExportLinkStore,
            Storage.RedisOfficeFilesExportLinkStore
        >();
        // Zona de la oficina (kit TenantTimeZones): proyección + reconciliación con el token M2M de plataforma.
        services.AddTenantTimeZoneProjection<CloudStorageDbContext>();
        services.AddTenantTimeZoneReconciliation<CloudStorageTenantTimeZoneTokenProvider>(configuration);
        services.AddScoped<IOfficeTimeZone, OfficeTimeZone>();
        AddLibraryOwnerClients(services, configuration);
        services.AddScoped<IScanClaims, SqlScanClaims>();
        services.AddScoped<IStorageLimitRepository, StorageLimitRepository>();
        services.AddScoped<IHeldFileRepository, HeldFileRepository>();
        services.AddScoped<ISignatureRequestRetentionRepository, SignatureRequestRetentionRepository>();
        services.AddScoped<CloudCopyDeletionSweep>();
        services.AddScoped<HeldFileKeeper>();
        services.AddScoped<IStorageReservationRepository, StorageReservationRepository>();
        services.AddScoped<StorageReservationCloser>();
        services.AddScoped<IStoragePolicyRepository, StoragePolicyRepository>();
        services.AddScoped<ITenantCloudConnectionRepository, TenantCloudConnectionRepository>();
        services.AddScoped<IStorageAuditRepository, StorageAuditRepository>();
        services.AddScoped<IFolderRepository, FolderRepository>();
        services.AddScoped<ISystemFolderProvisioner, SystemFolderProvisioner>();
        services.AddScoped<IShareLinkRepository, ShareLinkRepository>();
        services.AddScoped<IDmcaNoticeRepository, DmcaNoticeRepository>();
        services.AddScoped<Application.Legal.IDmcaNoticeListReader, DmcaNoticeListReader>();
        services.AddScoped<
            Persistence.Idempotency.IAdminIdempotencyStore,
            Persistence.Idempotency.EfAdminIdempotencyStore
        >();

        // Fotos de perfil públicas (GET storage/avatars/{fileId}): lookup cross-tenant + caché de aciertos.
        services.AddMemoryCache();
        services.AddSingleton<IPublicAvatarCache, MemoryPublicAvatarCache>();
        services.AddScoped<IPublicAvatarLookup, EfPublicAvatarLookup>();
        services.AddScoped<PublicAvatarReader>();
        services.AddScoped<
            TaxVision.CloudStorage.Application.CustomerAccess.ICustomerAccessRuleRepository,
            CustomerAccessRuleRepository
        >();
        services.AddScoped<
            TaxVision.CloudStorage.Application.CustomerAccess.ICustomerAccessRuleAuditRepository,
            CustomerAccessRuleAuditRepository
        >();

        // Topes de tamaño en BD (D-33): caché singleton por réplica, resolver scoped sobre el DbContext.
        services.AddScoped<IUploadSizePolicyRepository, UploadSizePolicyRepository>();
        services.AddScoped<IUploadSizePolicyAuditRepository, UploadSizePolicyAuditRepository>();
        services.AddSingleton<UploadPolicyCache>();
        services.AddScoped<IUploadPolicyResolver, UploadPolicyResolver>();
        services.AddScoped<IFilePolicyCatalogRepository, FilePolicyCatalogRepository>();
        services.AddSingleton<FilePolicyCatalogCache>();
        // Ajustes operativos de la plataforma (fila única en BD): caché singleton por réplica.
        services.AddScoped<IStoragePlatformSettingsRepository, StoragePlatformSettingsRepository>();
        services.AddSingleton<StoragePlatformSettingsCache>();
        services.AddScoped<IStoragePlatformSettingsProvider, StoragePlatformSettingsProvider>();

        services.Configure<CloudStorageOptions>(configuration.GetSection(CloudStorageOptions.SectionName));
        services
            .AddOptions<FileSourceClaimOptions>()
            .Bind(configuration.GetSection(FileSourceClaimOptions.SectionName));
        services
            .AddOptions<ObjectEncryptionBackfillOptions>()
            .Bind(configuration.GetSection(ObjectEncryptionBackfillOptions.SectionName));
        services
            .AddOptions<TaxVision.CloudStorage.Application.Sharing.PublicShareConflictRetryOptions>()
            .Bind(
                configuration.GetSection(
                    TaxVision.CloudStorage.Application.Sharing.PublicShareConflictRetryOptions.SectionName
                )
            )
            .Validate(o => o.MaxAttempts > 0, "CloudStorage:PublicShareConflictRetry:MaxAttempts must be positive.")
            .ValidateOnStart();
        services.Configure<MinioOptions>(configuration.GetSection(MinioOptions.SectionName));
        services.Configure<ClamAvOptions>(configuration.GetSection(ClamAvOptions.SectionName));
        services.Configure<ContentScannerOptions>(configuration.GetSection(ContentScannerOptions.SectionName));
        services.Configure<GoogleDriveOptions>(configuration.GetSection(GoogleDriveOptions.SectionName));
        services.Configure<OneDriveOptions>(configuration.GetSection(OneDriveOptions.SectionName));
        services.Configure<DropboxOptions>(configuration.GetSection(DropboxOptions.SectionName));
        services.AddSecretProtection();
        // F3-01 (D-69): re-cifra al arrancar lo que quedó con la clave anterior.
        services.AddScoped<SecretReEncryptionStore>();
        services.AddHostedService<SecretReEncryptionJob>();
        // SP-06: el código del destinatario externo sale cifrado hacia Notification (misma clave Encryption).
        services.AddProtectedPayloadProtection(configuration);
        services.AddHttpClient("google-drive-oauth", client => client.Timeout = TimeSpan.FromSeconds(20));
        services.AddHttpClient("google-drive-api", client => client.Timeout = TimeSpan.FromMinutes(10));
        services.AddHttpClient("onedrive-oauth", client => client.Timeout = TimeSpan.FromSeconds(20));
        services.AddHttpClient("onedrive-graph", client => client.Timeout = TimeSpan.FromMinutes(10));
        services.AddHttpClient("onedrive-upload", client => client.Timeout = TimeSpan.FromMinutes(10));
        services.AddHttpClient("dropbox-oauth", client => client.Timeout = TimeSpan.FromSeconds(20));
        services.AddHttpClient("dropbox-api", client => client.Timeout = TimeSpan.FromSeconds(30));
        services.AddHttpClient("dropbox-content", client => client.Timeout = TimeSpan.FromMinutes(10));
        // Apps de Google Drive, OneDrive y Dropbox guardadas en la base, editables desde la consola.
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<IDriveProviderAppRepository, DriveProviderAppRepository>();
        services.AddSingleton<DriveProviderAppsCache>();
        services.AddSingleton<IDriveProviderApps>(sp => sp.GetRequiredService<DriveProviderAppsCache>());
        services.AddSingleton<IDriveProviderAppsReloader>(sp => sp.GetRequiredService<DriveProviderAppsCache>());
        services.AddSingleton<IDriveProviderUrlReader, DriveProviderUrlReader>();
        services.AddScoped<IDriveProviderAppTester, DriveProviderAppTester>();
        services.AddHttpClient(DriveProviderAppTester.ClientName, client => client.Timeout = TimeSpan.FromSeconds(10));
        services.AddHostedService<DriveProviderAppsService>();
        services.AddScoped<IConnectedDrivesReader, ConnectedDrivesReader>();
        services.AddScoped<CloudProviderOAuthStateStore>();
        // External Drive: derecho, retirada (gracia de 30 días), revocación en el proveedor y avisos.
        services.AddScoped<ExternalDriveEntitlement>();
        services.AddScoped<CloudConnectionLifecycle>();
        services.AddScoped<ICloudProviderTokenRevoker, CloudProviderTokenRevoker>();
        services.AddScoped<CloudConnectionCompletion>();
        services.AddScoped<CloudConnectionDisconnector>();
        services.AddScoped<CloudConnectionResumer>();
        services.AddScoped<IGoogleDriveConnectionService, GoogleDriveConnectionService>();
        services.AddScoped<IOneDriveConnectionService, OneDriveConnectionService>();
        services.AddScoped<IDropboxConnectionService, DropboxConnectionService>();
        services.AddScoped<GoogleDriveFileMirror>();
        services.AddScoped<OneDriveFileMirror>();
        services.AddScoped<DropboxFileMirror>();
        services.AddScoped<IStoragePolicyProviderAdapter>(sp => sp.GetRequiredService<GoogleDriveFileMirror>());
        services.AddScoped<IStoragePolicyProviderAdapter>(sp => sp.GetRequiredService<OneDriveFileMirror>());
        services.AddScoped<IStoragePolicyProviderAdapter>(sp => sp.GetRequiredService<DropboxFileMirror>());
        services.AddScoped<StoragePolicyDispatcher>();
        services.AddScoped<IStoragePolicyDispatcher, StoragePolicyDispatcher>();
        services.AddHostedService<CloudStorageBackupWorker>();

        // Sin key = cliente INTERNO (red de Docker / loopback) — todas las operaciones reales:
        // bootstrap de buckets, upload/download/copy/delete server-side, multipart
        // initiate/complete/abort. Nunca depende de DNS público ni de Caddy/TLS, así que
        // MinioBucketBootstrapper no puede quedar bloqueado por un certificado o un DNS que
        // todavía no propagó en un deploy fresco.
        services.AddSingleton<IMinioClient>(provider =>
        {
            var options = provider.GetRequiredService<IOptions<MinioOptions>>().Value;
            if (
                string.IsNullOrWhiteSpace(options.Endpoint)
                || string.IsNullOrWhiteSpace(options.AccessKey)
                || string.IsNullOrWhiteSpace(options.SecretKey)
            )
                throw new InvalidOperationException("MinIO endpoint and credentials are required.");

            var builder = new MinioClient()
                .WithEndpoint(options.Endpoint)
                .WithCredentials(options.AccessKey, options.SecretKey);
            if (options.UseTls)
                builder = builder.WithSSL();
            return builder.Build();
        });

        // Key "public" = SOLO para generar URLs presignadas (upload policy / GET) que el
        // navegador del cliente debe poder alcanzar directo. Cae al mismo endpoint que el
        // interno si Minio:PublicEndpoint no está configurado (dev local: un solo host).
        services.AddKeyedSingleton<IMinioClient>(
            "public",
            (provider, _) =>
            {
                var options = provider.GetRequiredService<IOptions<MinioOptions>>().Value;
                if (string.IsNullOrWhiteSpace(options.AccessKey) || string.IsNullOrWhiteSpace(options.SecretKey))
                    throw new InvalidOperationException("MinIO endpoint and credentials are required.");

                var builder = new MinioClient()
                    .WithEndpoint(options.EffectivePublicEndpoint)
                    .WithCredentials(options.AccessKey, options.SecretKey);
                if (options.EffectivePublicUseTls)
                    builder = builder.WithSSL();
                return builder.Build();
            }
        );

        services.AddSingleton<IObjectStorage, MinioObjectStorage>();
        // F2-01 (CP-01 paso 3): el mismo cliente barre el prefijo de la oficina en la purga.
        services.AddSingleton<IObjectPrefixSweeper>(sp =>
            (IObjectPrefixSweeper)sp.GetRequiredService<IObjectStorage>()
        );
        // Zona temporal de servicio (foto del vehículo): solo escribe en el bucket temporal.
        services.AddSingleton<IStagingObjectWriter, MinioStagingObjectWriter>();
        // Consola de plataforma: archivos con problemas y huérfanos de la zona temporal.
        services.AddSingleton<IStagingObjectLister, MinioStagingObjectLister>();
        services.AddScoped<Application.Administration.IStagingOrphanScanner, StagingOrphanScanner>();
        services.AddScoped<Application.Administration.IProblemFilesReader, ProblemFilesReader>();

        // Fase U — mismo servidor MinIO, mismas credenciales root que arriba, pero via
        // AWSSDK.S3 (el SDK "Minio" no expone publicamente los primitivos de multipart
        // presign — ver docblock de IMultipartUploadStorage). Mismo split interno/publico
        // que IMinioClient arriba, y por la misma razon: Complete/Abort/Initiate son
        // operaciones reales, no deben depender de Caddy/DNS publico.
        services.AddSingleton<IAmazonS3>(provider =>
        {
            var options = provider.GetRequiredService<IOptions<MinioOptions>>().Value;
            if (
                string.IsNullOrWhiteSpace(options.Endpoint)
                || string.IsNullOrWhiteSpace(options.AccessKey)
                || string.IsNullOrWhiteSpace(options.SecretKey)
            )
                throw new InvalidOperationException("MinIO endpoint and credentials are required.");

            var scheme = options.UseTls ? "https" : "http";
            var config = new AmazonS3Config
            {
                ServiceURL = $"{scheme}://{options.Endpoint}",
                ForcePathStyle = true,
                UseHttp = !options.UseTls,
            };
            return new AmazonS3Client(options.AccessKey, options.SecretKey, config);
        });
        services.AddKeyedSingleton<IAmazonS3>(
            "public",
            (provider, _) =>
            {
                var options = provider.GetRequiredService<IOptions<MinioOptions>>().Value;
                if (string.IsNullOrWhiteSpace(options.AccessKey) || string.IsNullOrWhiteSpace(options.SecretKey))
                    throw new InvalidOperationException("MinIO endpoint and credentials are required.");

                var scheme = options.EffectivePublicUseTls ? "https" : "http";
                var config = new AmazonS3Config
                {
                    ServiceURL = $"{scheme}://{options.EffectivePublicEndpoint}",
                    ForcePathStyle = true,
                    UseHttp = !options.EffectivePublicUseTls,
                };
                return new AmazonS3Client(options.AccessKey, options.SecretKey, config);
            }
        );
        services.AddSingleton<IMultipartUploadStorage, S3MultipartUploadStorage>();
        services.AddSingleton<IObjectKeyBuilder, DefaultObjectKeyBuilder>();
        services.AddSingleton<IVirusScanner, ClamAvVirusScanner>();
        // Moderacion de contenido (T-20): la politica en BD decide; el scanner HTTP solo puntua.
        services.AddScoped<IContentScanner, ContentModerationScanner>();
        services.AddSingleton<ContentModerationPolicyCache>();
        services.AddScoped<IContentModerationPolicyRepository, ContentModerationPolicyRepository>();
        services.AddScoped<IContentModerationPolicyAuditRepository, ContentModerationPolicyAuditRepository>();
        services.AddScoped<IContentReviewQueue, ContentReviewQueue>();
        services.AddScoped<IModerationCaseRepository, ModerationCaseRepository>();
        services.AddScoped<IModerationFileLookup, ModerationFileLookup>();
        services.AddHttpClient<IContentClassifier, HttpContentClassifier>(
            "content-scanner",
            (sp, client) =>
                client.Timeout = TimeSpan.FromSeconds(
                    Math.Max(1, sp.GetRequiredService<IOptions<ContentScannerOptions>>().Value.TimeoutSeconds)
                )
        );
        services.AddSingleton<IFileContentInspector, FileContentInspector>();
        services.AddSingleton<IShareLinkPasswordHasher, Pbkdf2ShareLinkPasswordHasher>();
        services.AddSingleton<ISystemClock, SystemClock>();
        // Must run before Wolverine listeners so Scribe's platform layouts are not
        // dropped for a missing technical-tenant quota on a fresh database.
        services.AddHostedService<PlatformStorageLimitBootstrapper>();
        services.AddHostedService<MinioBucketBootstrapper>();
        services.AddHostedService<ExpiredUploadCleanupService>();
        services.AddHostedService<RecycleBinPurgeService>();
        services.AddHostedService<CloudCopyDeletionService>();
        services.AddScoped<SqlStuckScanRescueLock>();
        services.AddScoped<SqlTenantBackupLock>();
        services.AddHostedService<StuckScanRescueService>();
        services.AddHostedService<HeldFileReleaseService>();
        services.AddHostedService<FileSourceClaimReconciliationJob>();
        services.AddHostedService<StorageAccessLogRetentionService>();
        // D-51: solo cuenta versiones viejas por oficina (simulación); no borra.
        services.AddHostedService<ObjectVersionCensusService>();
        // D-84 (SP-15): reescribe cifrados los objetos viejos; en simulación solo cuenta.
        services.AddHostedService<ObjectEncryptionBackfillService>();
        // F2-03 (CP-22): infectados sin legal hold de más de 30 días → papelera vencida → purga.
        services.AddHostedService<InfectedQuarantineRetirementService>();
        // CP-18 (D-41): evidencia de moderación y expedientes DMCA de más de 3 años (en simulación).
        services
            .AddOptions<ModerationEvidenceRetentionOptions>()
            .Bind(configuration.GetSection(ModerationEvidenceRetentionOptions.SectionName));
        services.AddHostedService<ModerationEvidenceRetentionJob>();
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
        AddPermissionsPullRecovery(services);

        // Visibilidad por asignación (kit BuildingBlocks.CustomerVisibility): store de la proyección
        // sobre CloudStorageDbContext + reconciliación (siembra desde Customer con el token M2M de la
        // PlatformTenant) + flag (default OFF hasta sembrar). El consumer se engancha en Program.cs.
        services.AddCustomerVisibilityProjection<CloudStorageDbContext>();
        services.AddCustomerVisibilityReconciliation<CloudStoragePlatformTokenProvider>(configuration);
        services
            .AddOptions<CloudStorageVisibilityOptions>()
            .Bind(configuration.GetSection(CloudStorageVisibilityOptions.SectionName));
        // Flag per-item (Fase 4) — portal precarga reglas deny del cliente y las aplica en runtime.
        services
            .AddOptions<CloudStoragePerItemAccessOptions>()
            .Bind(configuration.GetSection(CloudStoragePerItemAccessOptions.SectionName));
        // Compuerta de lectura por origen: siempre registrada, el flag se lee en tiempo de ejecución.
        services
            .AddOptions<CloudStorageSourceReadGateOptions>()
            .Bind(configuration.GetSection(CloudStorageSourceReadGateOptions.SectionName));
        // Compuerta "solo por su dueño" (Communication y notas de voz): siempre registrada, flag en tiempo de ejecución.
        services
            .AddOptions<CloudStorageOwnerMediatedGateOptions>()
            .Bind(configuration.GetSection(CloudStorageOwnerMediatedGateOptions.SectionName));
        return services;
    }

    // RateLimit Fase 2 — piezas siempre registradas: el consumer del evento de Subscription
    // (TenantPlanCodeProjectionConsumer, mantiene la proyección al día incluso con el flag
    // apagado) y los lectores concretos de la proyección local. El mapeo a
    // BuildingBlocks.RateLimiting.ITenantPlanCodeReader/IPlanRateLimitReader que
    // RateLimitQuotaResolver realmente consume vive en Program.cs, condicional al flag
    // RateLimit:EnforceTierQuotas.
    //
    // Auditoria RateLimit hallazgo #2 — CloudStorage nunca tuvo un IServiceTokenAcquirer M2M
    // propio (es un servicio de recursos al que los demás llaman, no un llamador); se agrega
    // uno dedicado solo para que HttpPlanRateLimitReader pueda leer el catálogo de
    // Subscription (ver RateLimiting/ServiceTokenAcquirer.cs), cerrando el gap documentado en
    // Fase 2 — ya no cae a NullPlanRateLimitReader.
    private static void AddRateLimitTierQuotas(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<ITenantPlanCodeProjectionRepository, TenantPlanCodeProjectionRepository>();
        services.AddScoped<EfTenantPlanCodeReader>();
        // Gate de módulo Fase 1 — lector de módulos (la fuente se registra en Program.cs).
        services.AddCachedTenantEntitlementModulesReader<TaxVision.CloudStorage.Infrastructure.RateLimiting.EfTenantEntitlementModulesReader>();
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
    }

    // Orígenes por fila de la biblioteca: siempre registrados (codegen estático). Sin URL el cliente contesta
    // "no disponible" y esos orígenes salen en unavailableSources.
    private static void AddLibraryOwnerClients(IServiceCollection services, IConfiguration configuration)
    {
        services.AddHttpContextAccessor();
        services.Configure<LibraryOwnerOptions>(configuration.GetSection(LibraryOwnerOptions.SectionName));
        AddOwnerClient(services, configuration, HttpFileOwnerVisibilityClient.TasksClient, "Services:Tasks:BaseUrl");
        AddOwnerClient(
            services,
            configuration,
            HttpFileOwnerVisibilityClient.CorrespondenceClient,
            "Services:Correspondence:BaseUrl"
        );
        AddOwnerClient(
            services,
            configuration,
            HttpFileOwnerVisibilityClient.CommunicationClient,
            "Services:Communication:BaseUrl"
        );
        AddOwnerClient(services, configuration, HttpFileOwnerVisibilityClient.NotesClient, "Services:Notes:BaseUrl");
        services.AddScoped<IFileOwnerVisibilityClient, HttpFileOwnerVisibilityClient>();
    }

    private static void AddOwnerClient(
        IServiceCollection services,
        IConfiguration configuration,
        string name,
        string key
    )
    {
        services
            .AddHttpClient(
                name,
                (sp, http) =>
                {
                    var raw = configuration[key];
                    if (
                        !string.IsNullOrWhiteSpace(raw)
                        && Uri.TryCreate(NormalizeBaseUrl(raw), UriKind.Absolute, out var uri)
                    )
                        http.BaseAddress = uri;
                    var seconds = sp.GetRequiredService<IOptions<LibraryOwnerOptions>>().Value.OwnerTimeoutSeconds;
                    http.Timeout = TimeSpan.FromSeconds(Math.Max(1, seconds));
                }
            )
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
    }

    private static string NormalizeBaseUrl(string url) => url.EndsWith('/') ? url : url + "/";
}
