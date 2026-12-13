using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Infrastructure.RateLimiting;
using BuildingBlocks.Permissions;
using BuildingBlocks.Persistence;
using BuildingBlocks.TenantTimeZones;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Minio;
using TaxVision.Correspondence.Application.Abstractions;
using TaxVision.Correspondence.Application.Backfill;
using TaxVision.Correspondence.Application.Compose;
using TaxVision.Correspondence.Application.Ingest;
using TaxVision.Correspondence.Application.RateLimiting.Abstractions;
using TaxVision.Correspondence.Infrastructure.CloudStorage;
using TaxVision.Correspondence.Infrastructure.Connectors;
using TaxVision.Correspondence.Infrastructure.Customers;
using TaxVision.Correspondence.Infrastructure.Jobs;
using TaxVision.Correspondence.Infrastructure.Persistence;
using TaxVision.Correspondence.Infrastructure.Persistence.Repositories;
using TaxVision.Correspondence.Infrastructure.Postmaster;
using TaxVision.Correspondence.Infrastructure.RateLimiting;

namespace TaxVision.Correspondence.Infrastructure;

/// <summary>
/// Fase 2 agrega el primer repositorio real (CustomerEmailAddresses) más el backfill de
/// clientes preexistentes (TenantBackfillStates + cliente M2M a Customer.Api). Las fases
/// siguientes agregan más clientes HTTP, rate limiters, etc. a medida que exista dominio
/// real (mismo patron que Connectors arranco en su propia Fase 1).
/// </summary>
public static class DependencyInjection
{
    public static IServiceCollection AddCorrespondenceInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        var connectionString =
            configuration.GetConnectionString("Default")
            ?? throw new InvalidOperationException("Connection string 'Default' is missing.");

        services.AddDbContext<CorrespondenceDbContext>(options => options.UseSqlServer(connectionString));
        services.AddScoped<IUnitOfWork>(provider => provider.GetRequiredService<CorrespondenceDbContext>());
        // V2-F5-L11: participante de la purga de oficinas.
        services.AddScoped<
            BuildingBlocks.Messaging.TenantIntegrationEvents.ITenantPurgeParticipant,
            Purge.CorrespondenceTenantPurgeParticipant
        >();
        // PB-07: participante del borrado de un cliente.
        services.AddScoped<
            BuildingBlocks.Messaging.CustomerIntegrationEvents.ICustomerErasureParticipant,
            Purge.CorrespondenceCustomerErasureParticipant
        >();
        services.AddTenantTimeZoneProjection<CorrespondenceDbContext>();
        services.AddTenantTimeZoneReconciliation<TimeZones.CorrespondenceTenantTimeZoneTokenProvider>(configuration);
        services.AddScoped<
            TaxVision.Correspondence.Application.Abstractions.IOfficeTimeZone,
            TimeZones.OfficeTimeZone
        >();

        services.AddScoped<ICustomerEmailAddressRepository, CustomerEmailAddressRepository>();
        services.AddScoped<ITenantBackfillStateRepository, TenantBackfillStateRepository>();
        services.AddScoped<ITenantCustomerBackfillService, TenantCustomerBackfillService>();
        // Fase 16 — reconciliación periódica, reusa ICorrespondenceCustomerClient del backfill de arriba.
        services.AddScoped<IIncomingEmailRepository, IncomingEmailRepository>();
        services.AddScoped<IEmailThreadRepository, EmailThreadRepository>();
        services.AddScoped<IUnmatchedIncomingEmailRepository, UnmatchedIncomingEmailRepository>();
        // Fase 10 — compose/reply.
        services.AddScoped<IDraftRepository, DraftRepository>();
        services.AddScoped<IMailSearchRepository, MailSearchRepository>();
        services.AddScoped<IMailTitleReader, MailTitleReader>();
        services.AddScoped<IMailFileVisibilityReader, MailFileVisibilityReader>();
        services.AddScoped<IDeliveryNoticeRepository, DeliveryNoticeRepository>();

        // Visibilidad por cliente (kit compartido): proyección de asignaciones + reconciliación desde Customer.
        services.AddCustomerVisibilityProjection<CorrespondenceDbContext>();
        services.AddCustomerVisibilityReconciliation<Reconciliation.CorrespondencePlatformTokenProvider>(configuration);
        // Fase 14 — rastro mínimo de auditoría (solo escritura, ver ICorrespondenceAuditLogRepository).
        services.AddScoped<ICorrespondenceAuditLogRepository, CorrespondenceAuditLogRepository>();
        // Fase 6 — resuelve threading (4 capas) para RawMessageReceivedConsumer; Wolverine lo
        // inyecta como cualquier otro parámetro de Handle, igual que los repositorios de arriba.
        services.AddScoped<ThreadResolver>();
        services.AddScoped<IngestRejectionRecorder>();
        services.AddScoped<IncomingSenderResolver>();
        services.AddScoped<IncomingMailIngestor>();
        services.AddSingleton<IIngestMetrics, Observability.CorrespondenceIngestMetrics>();

        services
            .AddOptions<ServiceAuthClientOptions>()
            .Bind(configuration.GetSection(ServiceAuthClientOptions.SectionName));
        services.AddOptions<CustomerClientOptions>().Bind(configuration.GetSection(CustomerClientOptions.SectionName));
        services
            .AddOptions<ConnectorsClientOptions>()
            .Bind(configuration.GetSection(ConnectorsClientOptions.SectionName));
        services
            .AddOptions<CorrespondenceIngestOptions>()
            .Bind(configuration.GetSection(CorrespondenceIngestOptions.SectionName));
        services
            .AddOptions<CorrespondenceMinioOptions>()
            .Bind(configuration.GetSection(CorrespondenceMinioOptions.SectionName));
        services
            .AddOptions<CloudStorageClientOptions>()
            .Bind(configuration.GetSection(CloudStorageClientOptions.SectionName));
        services
            .AddOptions<PostmasterClientOptions>()
            .Bind(configuration.GetSection(PostmasterClientOptions.SectionName));
        services.AddOptions<DraftCleanupOptions>().Bind(configuration.GetSection(DraftCleanupOptions.SectionName));
        services
            .AddOptions<DraftSendReconciliationOptions>()
            .Bind(configuration.GetSection(DraftSendReconciliationOptions.SectionName));
        services
            .AddOptions<NotAClientMailRetentionOptions>()
            .Bind(configuration.GetSection(NotAClientMailRetentionOptions.SectionName))
            .Validate(o => !o.Enabled || o.RetentionDays > 0, "RetentionDays must be greater than zero.")
            .ValidateOnStart();

        // Fase 1 (hardening) — timeout 30s fijo. No estaba en el alcance textual de la Fase 1 del
        // plan (que solo nombra CorrespondenceCustomerClient/CloudStorageClient), pero es el mismo
        // gap de la misma clase en el mismo archivo: sin este cap cae al default de 100s del
        // framework, igual que PostmasterServiceTokenAcquirer ya lo tiene fijo (Postmaster
        // DependencyInjection.cs) — se corrige acá para no dejar la mitad del patrón sin aplicar.
        services.AddHttpClient<ICorrespondenceServiceTokenAcquirer, CorrespondenceServiceTokenAcquirer>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<ServiceAuthClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.AuthBaseUrl));
                http.Timeout = TimeSpan.FromSeconds(30);
            }
        );

        // Fase 1 (hardening) — timeout 30s fijo, mismo valor que ConnectorsClient/PostmasterClient
        // más abajo: este cliente se llama desde dentro de cada consumer de eventos de Customer
        // (backfill reactivo), sin cap podia retener capacidad del listener hasta 100s por mensaje.
        services.AddHttpClient<ICorrespondenceCustomerClient, CorrespondenceCustomerClient>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<CustomerClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = TimeSpan.FromSeconds(30);
            }
        );

        // Fase 5 — body fetch bajo demanda. Timeout 30s fijo en el HttpClient (mismo total que
        // Connectors ya se impone a sí mismo internamente contra el proveedor, ver
        // GetMessageBodyHandler.FetchTimeout); el retry 1x vive en ConnectorsClient, no acá.
        services.AddHttpClient<IConnectorsClient, ConnectorsClient>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<ConnectorsClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = TimeSpan.FromSeconds(30);
            }
        );

        // Fase 8 — cliente MinIO propio de Correspondence, credenciales scoped (IAM
        // correspondence-source, ver deploy/docker/minio/policies/correspondence-source.json),
        // nunca las root de CloudStorage. Mismo patrón D0/D1 que Signature.
        services.AddSingleton<IMinioClient>(sp =>
        {
            var opt = sp.GetRequiredService<IOptions<CorrespondenceMinioOptions>>().Value;
            var builder = new MinioClient().WithEndpoint(opt.Endpoint).WithCredentials(opt.AccessKey, opt.SecretKey);
            if (opt.UseTls)
                builder = builder.WithSSL();
            return builder.Build();
        });
        services.AddScoped<ICorrespondenceTempBucketUploader, CorrespondenceTempBucketUploader>();

        // Fase 8 — obtiene la URL presignada del attachment ya subido/escaneado por CloudStorage.
        // Fase 1 (hardening) — timeout 30s fijo: se llama desde un request de usuario en vivo
        // (adjuntar archivo al draft, pedir signed URL), mismo valor que el resto de este archivo.
        // La Api lo reemplaza por el bearer del pedido; sin él, el chequeo por empleado falla cerrado.
        services.TryAddScoped<IRequestUserToken, NoRequestUserToken>();
        services.AddHttpClient<ICloudStorageClient, CloudStorageClient>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<CloudStorageClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = TimeSpan.FromSeconds(30);
            }
        );

        // Fase 14 — cierre síncrono de la cadena de envío. Timeout 30s fijo (la request HTTP del
        // usuario que apretó "Enviar" está bloqueada esperando esto en vivo); sin retry — ver el
        // comentario de clase de PostmasterClient sobre por qué (idempotencia ya vive en Postmaster).
        services.AddHttpClient<IPostmasterClient, PostmasterClient>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<PostmasterClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = TimeSpan.FromSeconds(30);
            }
        );

        // Fase 16 — job de hardening final: DraftCleanupJob (plan §30, deshabilitado por default).
        services.AddHostedService<DraftCleanupJob>();
        services.AddScoped<IOutboxUnit, OutboxUnit>();
        services.AddScoped<DraftSendReconciler>();
        services.AddSingleton<DraftSendReconciliationJob>();
        services.AddHostedService(sp => sp.GetRequiredService<DraftSendReconciliationJob>());
        services.AddHostedService<NotAClientMailRetentionJob>();

        // Auto-reparación de la proyección CustomerEmailAddress vía el endpoint global de reconciliación
        // de Customer (cross-tenant, un solo token de PlatformTenant) + job periódico. Reusa el
        // IServiceTokenAcquirer compartido de BuildingBlocks (forwarding registrado en
        // AddRateLimitTierQuotas → CorrespondenceServiceTokenAcquirer), que pide el token para
        // PlatformTenant — única identidad que el gate del endpoint acepta. Es el único job de esta proyección.
        services.AddHttpClient<
            ICustomerReconciliationClient,
            Reconciliation.CorrespondenceCustomerReconciliationClient
        >(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<CustomerClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = TimeSpan.FromSeconds(30);
            }
        );
        services.AddHostedService<Scheduling.CustomerProjectionReconciliationJob>();

        // COR-10: dueños de buzones, para no llamar a Connectors en cada lectura de bandeja.
        services.AddScoped<IMailboxOwnershipRepository, Persistence.Repositories.MailboxOwnershipRepository>();
        services.AddScoped<Application.Projections.MailboxOwnershipReconciliation>();
        services
            .AddOptions<Scheduling.MailboxOwnershipReconciliationOptions>()
            .Bind(configuration.GetSection(Scheduling.MailboxOwnershipReconciliationOptions.SectionName));
        services.AddHostedService<Scheduling.MailboxOwnershipReconciliationJob>();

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
    // Program.cs, ANTES de AddTieredRateLimiting().
    private static void AddRateLimitTierQuotas(IServiceCollection services, IConfiguration config)
    {
        // HttpPlanRateLimitReader (BuildingBlocks.Infrastructure.RateLimiting) depende del
        // contrato compartido; CorrespondenceServiceTokenAcquirer ya lo implementa, solo falta el
        // forwarding.
        services.AddTransient<BuildingBlocks.Infrastructure.Security.IServiceTokenAcquirer>(sp =>
            (BuildingBlocks.Infrastructure.Security.IServiceTokenAcquirer)
                sp.GetRequiredService<ICorrespondenceServiceTokenAcquirer>()
        );

        services.AddScoped<ITenantPlanCodeProjectionRepository, TenantPlanCodeProjectionRepository>();
        services.AddScoped<EfTenantPlanCodeReader>();
        // Gate de módulo Fase 1 — lector de módulos (fuente en Program.cs).
        services.AddCachedTenantEntitlementModulesReader<TaxVision.Correspondence.Infrastructure.RateLimiting.EfTenantEntitlementModulesReader>();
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

    private static string NormalizeBaseUrl(string url) => url.EndsWith('/') ? url : url + "/";
}
