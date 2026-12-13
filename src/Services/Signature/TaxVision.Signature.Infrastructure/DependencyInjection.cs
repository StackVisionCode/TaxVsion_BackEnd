using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Infrastructure.Hosting;
using BuildingBlocks.Infrastructure.RateLimiting;
using BuildingBlocks.Infrastructure.Redis;
using BuildingBlocks.Infrastructure.Security;
using BuildingBlocks.Permissions;
using BuildingBlocks.Persistence;
using BuildingBlocks.Quotas;
using BuildingBlocks.TenantTimeZones;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Minio;
using StackExchange.Redis;
using TaxVision.Signature.Application.Abstractions;
using TaxVision.Signature.Application.Abstractions.Delivery;
using TaxVision.Signature.Application.Abstractions.Sealing;
using TaxVision.Signature.Application.Categories;
using TaxVision.Signature.Application.Delivery;
using TaxVision.Signature.Application.Documents;
using TaxVision.Signature.Application.Documents.Verification;
using TaxVision.Signature.Application.Limits;
using TaxVision.Signature.Application.Platform;
using TaxVision.Signature.Application.Profiles.EffectiveSignature;
using TaxVision.Signature.Application.RateLimiting.Abstractions;
using TaxVision.Signature.Application.Requests.Commands.FromForm;
using TaxVision.Signature.Application.Requests.Preparer;
using TaxVision.Signature.Application.Sealing;
using TaxVision.Signature.Application.Templates.Commands.Instantiate;
using TaxVision.Signature.Infrastructure.Audit;
using TaxVision.Signature.Infrastructure.Consents;
using TaxVision.Signature.Infrastructure.Locking;
using TaxVision.Signature.Infrastructure.Messaging;
using TaxVision.Signature.Infrastructure.Permissions;
using TaxVision.Signature.Infrastructure.Persistence;
using TaxVision.Signature.Infrastructure.Persistence.Queries;
using TaxVision.Signature.Infrastructure.Persistence.Repositories;
using TaxVision.Signature.Infrastructure.RateLimiting;
using TaxVision.Signature.Infrastructure.Scheduling;
using TaxVision.Signature.Infrastructure.Sealing;
using TaxVision.Signature.Infrastructure.Sealing.Cms;
using TaxVision.Signature.Infrastructure.Sealing.HttpClients;
using TaxVision.Signature.Infrastructure.Sealing.Pades;
using TaxVision.Signature.Infrastructure.Security;
using TaxVision.Signature.Infrastructure.Validation;

namespace TaxVision.Signature.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddSignatureInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        var connectionString =
            configuration.GetConnectionString("Default")
            ?? throw new InvalidOperationException("Connection string 'Default' is missing.");

        services.AddDbContext<SignatureDbContext>(options => options.UseSqlServer(connectionString));
        services.AddScoped<IUnitOfWork>(provider => provider.GetRequiredService<SignatureDbContext>());
        // V2-F5-L11: participante de la purga de oficinas.
        services.AddScoped<
            BuildingBlocks.Messaging.TenantIntegrationEvents.ITenantPurgeParticipant,
            Purge.SignatureTenantPurgeParticipant
        >();
        // PB-07: "Delete client" y lo que lo impide (legal hold, última declaración firmada).
        services.AddScoped<
            BuildingBlocks.Messaging.CustomerIntegrationEvents.ICustomerErasureParticipant,
            Purge.SignatureCustomerErasureParticipant
        >();
        services.AddScoped<Application.Purge.ICustomerErasureHoldsReader, Purge.CustomerErasureHoldsReader>();

        // Cifrado compartido (Encryption:MasterKey) para el secreto HMAC del audit trail.
        services.AddSecretProtection();

        // Repositorios y servicios de dominio auxiliares.
        services.AddScoped<ITenantSignatureSettingsRepository, TenantSignatureSettingsRepository>();
        services.AddScoped<ISignatureRequestRepository, SignatureRequestRepository>();
        // Read service base + decorator con caché distribuida (30s TTL) para el listado
        // del dashboard staff. El decorator resuelve el inner service explícitamente para
        // evitar recursión infinita al pedir ISignatureRequestReadService.
        services.AddScoped<SignatureRequestReadService>();
        services.AddScoped<ISignatureRequestReadService>(sp => new CachedSignatureRequestReadService(
            sp.GetRequiredService<SignatureRequestReadService>(),
            sp.GetRequiredService<Microsoft.Extensions.Caching.Distributed.IDistributedCache>()
        ));
        // La invalidación de la caché de lista la sirve el MISMO decorator (scoped): misma instancia.
        services.AddScoped<ISignatureRequestListCacheInvalidator>(sp =>
            (CachedSignatureRequestReadService)sp.GetRequiredService<ISignatureRequestReadService>()
        );
        // Gate de visibilidad por asignación para el detalle (mismo criterio que el filtro de lista).
        services.AddScoped<ISignatureRequestVisibilityGate, SignatureRequestVisibilityGate>();
        services.AddScoped<ISignatureWorkReadService, SignatureWorkReadService>();
        // Resumen del widget de firmas: sin caché (decisión del dueño).
        services.AddScoped<ISignatureRequestsSummaryReader, SignatureRequestsSummaryReader>();
        services.AddScoped<ISignatureTemplateRepository, SignatureTemplateRepository>();
        services.AddScoped<ITenantSignatureCategoryRepository, TenantSignatureCategoryRepository>();
        services.AddScoped<ISignatureCategoryResolver, SignatureCategoryResolver>();
        services.AddScoped<ISignatureProfileRepository, SignatureProfileRepository>();
        services.AddScoped<IEffectiveSignatureResolver, EffectiveSignatureResolver>();
        // Retiro y cambio de preparador: trabajo del empleado en las solicitudes + reasignación auditada.
        services.AddScoped<ISignatureRequestStaffWorkRepository, SignatureRequestStaffWorkRepository>();
        services.AddScoped<PreparerReassigner>();
        services.AddScoped<ISignatureTemplateReadService, SignatureTemplateReadService>();
        services.AddScoped<ISignatureAnalyticsRepository, SignatureAnalyticsRepository>();
        services.AddScoped<ISignatureAnalyticsReadService, SignatureAnalyticsReadService>();
        services.AddScoped<IDocumentValidationRepository, DocumentValidationRepository>();
        services.AddSingleton<IPdfInspector, PdfSharpPdfInspector>();
        services.AddScoped<IDocumentLimitsResolver, TenantDocumentLimitsResolver>();
        // F6 — límites efectivos (plan + excepción + oficina) y valores de plataforma con caché por réplica.
        services.AddScoped<ITenantSignatureLimitsRepository, TenantSignatureLimitsRepository>();
        services.AddScoped<ISignatureLimitsResolver, SignatureLimitsResolver>();
        // Cuota de solicitudes de firma en el libro común; el modo sale de SignatureQuotaPolicy (caché corta).
        services.AddQuotaLedger<SignatureDbContext>();
        services.AddMemoryCache();
        services.AddScoped<Application.Quota.Policy.ISignatureQuotaPolicyRepository, SignatureQuotaPolicyRepository>();
        services.AddScoped<Application.Quota.ISignatureQuotaModeReader, Quota.CachedSignatureQuotaModeReader>();
        // Inv. 08 F3: al arrancar, Subscription recibe el modo vigente de la cuota de firmas.
        services.AddQuotaModeAnnouncer<Application.Quota.Policy.SignatureQuotaModeSource>();
        // Idempotency-Key de las escrituras de plataforma.
        services.AddScoped<
            Persistence.Idempotency.IAdminIdempotencyStore,
            Persistence.Idempotency.EfAdminIdempotencyStore
        >();
        services
            .AddOptions<Application.Quota.SignatureQuotaOptions>()
            .Bind(configuration.GetSection(Application.Quota.SignatureQuotaOptions.SectionName));
        services.AddSingleton<Application.Quota.SignatureUsagePublisher>();
        services.AddScoped<Application.Quota.SignatureRequestQuota>();
        services.AddScoped<Application.StorageSpace.SignatureStorageReservation>();
        services.AddScoped<Application.Requests.FinalFilesStateReader>();
        services.AddScoped<Application.Quota.ISignatureQuotaUsageReader, Quota.EfSignatureQuotaUsageReader>();
        services.AddScoped<ISignaturePlatformSettingsRepository, SignaturePlatformSettingsRepository>();
        services.AddSingleton<SignaturePlatformSettingsCache>();
        services.AddScoped<ISignaturePlatformSettingsProvider, SignaturePlatformSettingsProvider>();
        // Estilo de estampado (marco, fecha, letra automática): lo leen sellado, copias parciales y vista pública.
        services.AddScoped<IStampStyleResolver, StampStyleResolver>();
        services.AddScoped<SignatureImageScanGate>();
        services.AddScoped<SealingDocumentProcessor>();
        services.AddScoped<SealingCertificateBuilder>();
        services.AddScoped<SignatureRequestFromFormBuilder>();
        services.AddScoped<SignatureRequestFromTemplateBuilder>();
        services.AddScoped<IRequestDocumentVerifier, RequestDocumentVerifier>();
        services.AddScoped<ISignedDocumentDeliveryRepository, SignedDocumentDeliveryRepository>();
        services.AddScoped<ISignedDocumentDeliveryIssuer, SignedDocumentDeliveryIssuer>();
        services
            .AddOptions<DeliveryIssuanceLockOptions>()
            .Bind(configuration.GetSection(DeliveryIssuanceLockOptions.SectionName));
        services.AddScoped<IDeliveryIssuanceLock, SqlDeliveryIssuanceLock>();
        services.AddScoped<CustomerPortalCopier>();
        services.AddScoped<IFileSourceDeclarationPublisher, FileSourceDeclarationPublisher>();
        services.AddScoped<ISignatureOriginalFileQuery, SignatureOriginalFileQuery>();
        services.AddScoped<ISignatureTemplateFileQuery, SignatureTemplateFileQuery>();
        services.AddScoped<DeliverableFiles>();
        // El token de la entrega viaja cifrado a Notification (misma clave ENCRYPTION_MASTER_KEY).
        services.AddProtectedPayloadProtection(configuration);
        services.AddScoped<IConsentEventRepository, ConsentEventRepository>();
        services.AddSingleton<IConsentTextProvider, StaticConsentTextProvider>();
        services.AddScoped<ISignatureAuditRepository, SignatureAuditRepository>();
        services.AddScoped<IAuditChainAppender, HmacAuditChainAppender>();
        services.AddScoped<IAuditChainVerifier, HmacAuditChainVerifier>();
        services.AddScoped<SqlAuditChainLock>();
        services.AddScoped<ISealedAuditGapQuery, SealedAuditGapQuery>();
        services.AddScoped<Application.Platform.IFailedSealsReader, FailedSealsReader>();
        services.AddScoped<ICompletedAuditBackfillStore, CompletedAuditBackfillStore>();

        // CMS signer (BouncyCastle). Registrado sólo si hay certificado configurado —
        // permite arrancar en dev sin PFX. En producción es obligatorio para PAdES-B.
        //
        // PAdES-B ByteRange: PadesBSealer agrega la firma por incremental update (Signature
        // Dictionary + /ByteRange + /Contents) y firma los bytes del ByteRange. La integridad
        // valida; la identidad no es de confianza mientras el certificado sea autofirmado.
        // Requiere PadesCmsSigner + IncrementalSignatureAppender.
        services.AddOptions<CmsSignerOptions>().Bind(configuration.GetSection(CmsSignerOptions.SectionName));
        services.AddOptions<PadesOptions>().Bind(configuration.GetSection(PadesOptions.SectionName));
        var cmsConfigured = !string.IsNullOrWhiteSpace(
            configuration[$"{CmsSignerOptions.SectionName}:CertificatePath"]
        );
        if (cmsConfigured)
        {
            services.AddSingleton<PadesCmsSigner>();
            services.AddSingleton(sp => new IncrementalSignatureAppender(
                sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<PadesOptions>>().Value
            ));
            services.AddSingleton<ICmsPdfSigner, PadesBSealer>();
        }

        // TSA (RFC 3161) para PAdES-B-T. Registrado siempre — el CmsSigner lo consulta
        // opcionalmente. Sin configuración explícita apunta a DigiCert.
        services.AddOptions<TsaClientOptions>().Bind(configuration.GetSection(TsaClientOptions.SectionName));
        services.AddHttpClient<ITimestampAuthorityClient, FreeTsaClient>(
            (sp, client) =>
                client.Timeout = TimeSpan.FromSeconds(
                    Math.Max(1, sp.GetRequiredService<IOptions<TsaClientOptions>>().Value.TimeoutSeconds)
                )
        );

        // PAdES-B-LT: fetchers de CRL/OCSP + enricher que agrega el DSS al PDF firmado.
        // Cachean por dia (CRL) y 6h (OCSP) usando IDistributedCache (Redis o memoria).
        services.AddHttpClient<CrlFetcher>();
        services.AddHttpClient<OcspFetcher>();
        services.AddSingleton<LongTermValidationEnricher>();

        // Background schedulers (Fases 5 y 9). Se registran siempre; el purge además tiene
        // un feature flag propio (default OFF) para evitar borrar por accidente en dev.
        services.AddHostedService<ExpirationScheduler>();
        // SP-19 (D-98): pone vencimiento a los enlaces abiertos que se enviaron sin él.
        services.AddHostedService<SigningLinkExpirationBackfillJob>();
        // Red de seguridad para la carrera FileAvailable-vs-create: promueve Draft → Ready los
        // borradores cuyo archivo ya está disponible pero se quedaron sin promover.
        services.AddHostedService<ReadyReconciliationScheduler>();
        services.AddHostedService<ReminderScheduler>();
        // F3 — Scheduled Send: barre Scheduled cuya hora llegó y las envía vía SendCommand.
        services.AddHostedService<ScheduledSendScheduler>();
        services.AddOptions<PurgeSchedulerOptions>().Bind(configuration.GetSection(PurgeSchedulerOptions.SectionName));
        services.AddHostedService<PurgeScheduler>();
        // F3-01 (SP-31): cifra al arrancar los PTIN/EFIN que quedaron en claro.
        services.AddScoped<PreparerIdentifierEncryptionStore>();
        services.AddHostedService<PreparerIdentifierEncryptionJob>();
        // F3-01 (D-69): re-cifra al arrancar lo que quedó con la clave anterior.
        services.AddScoped<SecretReEncryptionStore>();
        services.AddHostedService<SecretReEncryptionJob>();
        // Retención de borradores sin enviar (default 30 días); los borradores no expiran por reloj de firma.
        services
            .AddOptions<DraftRetentionSchedulerOptions>()
            .Bind(configuration.GetSection(DraftRetentionSchedulerOptions.SectionName));
        services.AddHostedService<DraftRetentionScheduler>();
        // CP-19 (D-41): quita IP y navegador de los consentimientos de oficinas purgadas hace 7 años (en simulación).
        services
            .AddOptions<TaxVision.Signature.Infrastructure.Purge.ConsentEventRetentionOptions>()
            .Bind(
                configuration.GetSection(
                    TaxVision.Signature.Infrastructure.Purge.ConsentEventRetentionOptions.SectionName
                )
            );
        services.AddHostedService<TaxVision.Signature.Infrastructure.Purge.ConsentEventRetentionJob>();
        // SIG-2 — vuelve a pedir el sellado de las completadas que quedaron sin sellar.
        services
            .AddOptions<SealingReconciliationOptions>()
            .Bind(configuration.GetSection(SealingReconciliationOptions.SectionName));
        services.TryAddSingleton(TimeProvider.System);
        services.AddHostedService<SealingReconciliationScheduler>();
        // SIG-1 — intentos de firmar, verificar el PIN o rechazar cuando chocan con otra escritura.
        services
            .AddOptions<TaxVision.Signature.Application.Requests.Public.PublicSigningConflictRetryOptions>()
            .Bind(
                configuration.GetSection(
                    TaxVision.Signature.Application.Requests.Public.PublicSigningConflictRetryOptions.SectionName
                )
            )
            .Validate(o => o.MaxAttempts > 0, "Signature:PublicConflictRetry:MaxAttempts must be positive.")
            .ValidateOnStart();

        // Distributed lock + cache (Redis). Si no hay connection string se degrada a no-op.
        var redisConnectionString = configuration.GetConnectionString("Redis");
        if (!string.IsNullOrWhiteSpace(redisConnectionString))
        {
            services.AddTaxVisionRedis(redisConnectionString);
            services.AddSingleton<IDistributedLock, RedisDistributedLock>();
            services.AddStackExchangeRedisCache(options =>
            {
                options.ConfigurationOptions = RedisConnectionRegistration.CreateOptions(redisConnectionString);
                options.InstanceName = "signature:";
            });
        }
        else
        {
            services.AddSingleton<IDistributedLock, NoOpDistributedLock>();
            services.AddDistributedMemoryCache();
        }
        services.AddScoped<ICustomerEmailProjectionRepository, CustomerEmailProjectionRepository>();

        // P2 — visibilidad por-cliente (kit compartido BuildingBlocks.CustomerVisibility): store de la
        // proyección sobre SignatureDbContext + reconciliación (siembra desde Customer con el token M2M de
        // la PlatformTenant) + flag (default OFF hasta sembrar). El consumer se engancha en Program.cs.
        services.AddCustomerVisibilityProjection<SignatureDbContext>();
        services.AddCustomerVisibilityReconciliation<Reconciliation.SignaturePlatformTokenProvider>(configuration);
        services
            .AddOptions<TaxVision.Signature.Application.Abstractions.SignatureVisibilityOptions>()
            .Bind(
                configuration.GetSection(
                    TaxVision.Signature.Application.Abstractions.SignatureVisibilityOptions.SectionName
                )
            );

        services.AddScoped<ITenantBrandingRefRepository, TenantBrandingRefRepository>();
        services.AddScoped<ISealedDocumentLookup, Verification.SealedDocumentLookup>();
        services.AddScoped<ISealedDocumentsExportReader, Exports.SealedDocumentsExportReader>();
        services.AddScoped<IFileMetadataRefRepository, FileMetadataRefRepository>();
        services.AddScoped<ISignerRoleAuditSnapshotRepository, SignerRoleAuditSnapshotRepository>();
        // RBAC Fase 7 (RBAC_Hardening_Plan.md) -- proyeccion local de permisos de AUTORIZACION
        // consultada por ProjectionPermissionsSource cuando Authorization:PermissionsSource=
        // "Projection". Distinta de ISignerRoleAuditSnapshotRepository de arriba (esa alimenta
        // la proyeccion de auditoria, no de autorizacion). La misma instancia scoped
        // satisface el puerto local rico (para los consumers) y el puerto compartido y angosto de
        // BuildingBlocks (para la autorizacion), evitando dos lecturas separadas del mismo dato.
        services.AddScoped<AuthzUserPermissionsProjectionRepository>();
        services.AddScoped<IAuthzUserPermissionsProjectionRepository>(sp =>
            sp.GetRequiredService<AuthzUserPermissionsProjectionRepository>()
        );
        services.AddScoped<BuildingBlocks.Permissions.IUserPermissionsProjectionReader>(sp =>
            sp.GetRequiredService<AuthzUserPermissionsProjectionRepository>()
        );
        services.AddScoped<IAuthzRolePermissionsProjectionRepository, AuthzRolePermissionsProjectionRepository>();
        services.AddScoped<IAuditSecretFactory, AuditSecretFactory>();
        services.AddOptions<SignerJwtOptions>().Bind(configuration.GetSection(SignerJwtOptions.SectionName));
        services.AddSingleton<IRsaKeyProvider, RsaSigningKeyProvider>();
        services.AddSingleton<ISigningTokenService, SigningTokenService>();
        // Denylist de jti distribuida (Redis vía ICacheService), para que una revocación por-token
        // valga en toda la flota. Scoped como el resto de lectores que dependen de ICacheService.
        services.AddScoped<IJtiDenylist, CachedJtiDenylist>();
        services.AddSingleton<IPinHasher, Pbkdf2PinHasher>();
        services.AddSingleton<IOtpCodeGenerator, CryptoOtpCodeGenerator>();

        // Sealing worker: engines puros (singleton) + HTTP clients con token M2M.
        // PdfSharp 6.x requires an explicit IFontResolver — register once, process-wide.
        if (PdfSharp.Fonts.GlobalFontSettings.FontResolver is null)
            PdfSharp.Fonts.GlobalFontSettings.FontResolver = new SealingFontResolver();
        services.AddSingleton<IDocumentSealingEngine, PdfSharpSealingEngine>();
        services.AddSingleton<ICertificateOfCompletionRenderer, PdfSharpCertificateRenderer>();
        services.AddSingleton<IPartialCopyRenderer, PdfSharpPartialCopyRenderer>();

        services
            .AddOptions<ServiceAuthClientOptions>()
            .Bind(configuration.GetSection(ServiceAuthClientOptions.SectionName));
        services
            .AddOptions<CloudStorageClientOptions>()
            .Bind(configuration.GetSection(CloudStorageClientOptions.SectionName));
        services.AddOptions<CustomerClientOptions>().Bind(configuration.GetSection(CustomerClientOptions.SectionName));
        services.AddOptions<SignatureMinioOptions>().Bind(configuration.GetSection(SignatureMinioOptions.SectionName));

        services.AddHttpClient<ISignatureServiceTokenAcquirer, SignatureServiceTokenAcquirer>(
            (sp, http) =>
            {
                var opt =
                    sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<ServiceAuthClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.AuthBaseUrl));
            }
        );

        AddRateLimitTierQuotas(services, configuration);

        // Fase D1 — cliente MinIO propio de Signature, credenciales scoped (IAM
        // signature-source, ver deploy/docker/minio/policies/signature-source.json),
        // nunca las root de CloudStorage. Solo para el StageAsync del sellado; el
        // DownloadAsync del original sigue via el HttpClient de abajo.
        services.AddSingleton<Minio.IMinioClient>(sp =>
        {
            var opt = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<SignatureMinioOptions>>().Value;
            var builder = new Minio.MinioClient()
                .WithEndpoint(opt.Endpoint)
                .WithCredentials(opt.AccessKey, opt.SecretKey);
            if (opt.UseTls)
                builder = builder.WithSSL();
            return builder.Build();
        });

        services.AddHttpClient<ISignatureCloudStorageClient, SignatureCloudStorageClient>(
            (sp, http) =>
            {
                var opt =
                    sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<CloudStorageClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
            }
        );

        // Tope corto: quien envía espera esta respuesta, y sin ella el envío sigue.
        services.AddHttpClient<Application.StorageSpace.ISignatureStorageSpaceClient, SignatureStorageSpaceClient>(
            (sp, http) =>
            {
                var opt =
                    sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<CloudStorageClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = TimeSpan.FromSeconds(5);
            }
        );

        // Auto-reparación de la proyección CustomerEmailProjection: cliente M2M al endpoint global de
        // reconciliación de Customer + job periódico. Reusa el IServiceTokenAcquirer compartido (pide el
        // token para PlatformTenant, única identidad que el gate del endpoint acepta).
        services.AddHttpClient<ICustomerReconciliationClient, Reconciliation.SignatureCustomerReconciliationClient>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<CustomerClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = TimeSpan.FromSeconds(30);
            }
        );
        services.AddHostedService<CustomerProjectionReconciliationJob>();

        // Backfill de arranque de TenantBrandingRefs (nombre + subdominio de las oficinas anteriores a sus
        // consumers) desde el directorio M2M de Tenant. Solo lo usa ese backfill: el sellado lee la proyección.
        services
            .AddOptions<Seed.TenantClientOptions>()
            .Bind(configuration.GetSection(Seed.TenantClientOptions.SectionName));
        services.AddHttpClient<Seed.ITenantDirectoryClient, Seed.TenantDirectoryClient>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<Seed.TenantClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = TimeSpan.FromSeconds(30);
            }
        );
        services.AddHostedService<Seed.TenantBrandingBackfillService>();

        AddPermissionsPullRecovery(services);

        // Zona de cada oficina: eventos de Tenant + reconciliación contra su directorio.
        services.AddTenantTimeZoneProjection<SignatureDbContext>();
        // Guard de las rutas de plataforma con {tenantId}: existe la oficina en la proyección local.
        services.AddTenantProjectionRouteDirectory<SignatureDbContext>();
        services.AddTenantTimeZoneReconciliation<Reconciliation.SignatureTenantTimeZoneTokenProvider>(configuration);
        services.AddScoped<IOfficeTimeZone, TimeZones.OfficeTimeZone>();

        return services;
    }

    // RateLimit Fase 2 — piezas siempre registradas: el consumer del evento de Subscription
    // (mantiene la proyección al día incluso con el flag apagado) y los lectores concretos. El
    // mapeo a ITenantPlanCodeReader/IPlanRateLimitReader (los que RateLimitQuotaResolver
    // realmente consume) es condicional al flag RateLimit:EnforceTierQuotas — decidido en
    // Program.cs, ANTES de AddTieredRateLimiting().
    private static void AddRateLimitTierQuotas(IServiceCollection services, IConfiguration configuration)
    {
        // HttpPlanRateLimitReader (BuildingBlocks.Infrastructure.RateLimiting) depende del
        // contrato compartido; SignatureServiceTokenAcquirer ya lo implementa (F25 + Fase 2), solo
        // falta el forwarding.
        services.AddTransient<BuildingBlocks.Infrastructure.Security.IServiceTokenAcquirer>(sp =>
            (BuildingBlocks.Infrastructure.Security.IServiceTokenAcquirer)
                sp.GetRequiredService<ISignatureServiceTokenAcquirer>()
        );

        services.AddScoped<ITenantPlanCodeProjectionRepository, TenantPlanCodeProjectionRepository>();
        services.AddScoped<EfTenantPlanCodeReader>();
        services.AddScoped<CachedTenantPlanCodeReader>(sp => new CachedTenantPlanCodeReader(
            sp.GetRequiredService<BuildingBlocks.Caching.ICacheService>(),
            sp.GetRequiredService<EfTenantPlanCodeReader>()
        ));

        // Gate de módulo Fase 1 (piloto Signature) — lector de módulos de la misma proyección. La
        // fuente ITenantModuleEntitlementsSource (BuildingBlocks.Web) que lo consume se registra en
        // Program.cs, donde el Api ya referencia Web.
        services.AddCachedTenantEntitlementModulesReader<RateLimiting.EfTenantEntitlementModulesReader>();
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

    private static string NormalizeBaseUrl(string url) => url.EndsWith('/') ? url : url + "/";
}
