using System.Reflection;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Infrastructure.Caching;
using BuildingBlocks.Infrastructure.RateLimiting;
using BuildingBlocks.Infrastructure.Redis;
using BuildingBlocks.Messaging;
using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using BuildingBlocks.Permissions;
using BuildingBlocks.Persistence;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Common;
using BuildingBlocks.Web.Health;
using BuildingBlocks.Web.Hosting;
using BuildingBlocks.Web.Middleware;
using BuildingBlocks.Web.Observability;
using BuildingBlocks.Web.Ops;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.ResourceAuthorization;
using BuildingBlocks.Web.Security;
using BuildingBlocks.Web.Session;
using JasperFx.CodeGeneration.Model;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Serilog;
using StackExchange.Redis;
using TaxVision.CloudStorage.Api.Common;
using TaxVision.CloudStorage.Api.Messaging;
using TaxVision.CloudStorage.Application.Configuration;
using TaxVision.CloudStorage.Application.Files.Commands;
using TaxVision.CloudStorage.Domain.Sharing;
using TaxVision.CloudStorage.Infrastructure;
using TaxVision.CloudStorage.Infrastructure.Persistence;
using TaxVision.CloudStorage.Infrastructure.Security;
using TaxVision.CloudStorage.Infrastructure.Storage;
using Wolverine;
using Wolverine.EntityFrameworkCore;
using Wolverine.ErrorHandling;
using Wolverine.RabbitMQ;
using Wolverine.SqlServer;

var builder = WebApplication.CreateBuilder(args);

builder.Host.UseTaxVisionSerilog("cloudstorage-service", logger => logger.RedactShareLinkSecrets());
builder
    .Services.AddControllers(options => options.Filters.Add<ClientQuotaErrorFilter>())
    .AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()))
    .AddActorTypeAuthorization();
builder.Services.AddOpenApi();
builder.Services.AddSwaggerGen();

builder.Services.AddBuildingBlocks();
builder.Services.AddTimeZoneSelfCheck();

// Auditoría de operadores de plataforma: la Api sella el comando solo si está encendida.
builder.Services.Configure<BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformAuditOptions>(
    builder.Configuration.GetSection(
        BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformAuditOptions.SectionName
    )
);
builder.Services.AddCloudStorageInfrastructure(builder.Configuration);

// Dominio de la plataforma: el callback OAuth de Drive/OneDrive/Dropbox vuelve al subdominio del
// tenant solo si es *.{BaseDomain}. Va junto a ListenForPlatformSettings() en Wolverine.
builder.Services.AddPlatformSettings(builder.Configuration);

// Resolver async del scope para las queries de listado (visibilidad por asignación). Vive en Api porque
// consume ClaimsPrincipal + IUserPermissionsSource; cada controller lo llama antes de bus.InvokeAsync.
builder.Services.AddScoped<
    TaxVision.CloudStorage.Api.Common.IStorageActorScopeResolver,
    TaxVision.CloudStorage.Api.Common.StorageActorScopeResolver
>();

// Biblioteca de archivos: permisos, módulos y clientes asignados de quien llama, resueltos antes del bus.
builder.Services.AddScoped<
    TaxVision.CloudStorage.Api.Common.ILibraryAccessResolver,
    TaxVision.CloudStorage.Api.Common.LibraryAccessResolver
>();
builder.Services.AddRedisCache(builder.Configuration);
builder.Services.AddSessionDenylist(builder.Configuration);
builder.Services.AddTaxVisionJwtAuthentication(builder.Configuration);
builder.Services.AddTaxVisionOpenTelemetry(builder.Configuration, "cloudstorage-service");

// Migrado de las 13 policies enumeradas a mano (RequireClaim("perm", ...), sin bypass de
// PlatformAdmin) al mecanismo compartido de BuildingBlocks.Web — ActorType F4 del plan de
// autorización. Mismo criterio que los 11 servicios "estándar": PermissionPolicyProvider ya
// incluye el bypass de PlatformAdmin (ClaimsPrincipalExtensions.HasPermission), alineando
// CloudStorage con el resto del monorepo.
builder.Services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();

// Rutas internal/*: solo token de servicio (actor_type=Service), nunca uno de operador ni de oficina.
builder
    .Services.AddAuthorizationBuilder()
    .AddPolicy("ServiceOnly", policy => policy.RequireClaim("actor_type", "Service"));

// Gate de módulo: exige que el plan del tenant habilite el módulo del permiso. El escalón se decide
// POR MÓDULO en `Authorization:ModuleGate` (ver ModuleGateSettings); un módulo fuera del escalón
// sigue en log-only. El registro valida la lista al arrancar. El lector de la proyección local
// (ITenantEntitlementModulesReader) lo registra la Infrastructure.
BuildingBlocks.Web.ActorTypeAuthorization.ModuleGateRegistration.AddModuleGate(builder.Services, builder.Configuration);

// V2-F5-L12: el token de solo exportación de una oficina cerrada solo entra a las acciones de exportación.
BuildingBlocks.Web.ActorTypeAuthorization.ClosedTenantExportRegistration.AddClosedTenantExportAccess(builder.Services);

// CP-09 (D-91): el token de solo descarga del portal de una oficina cerrada solo lista y descarga lo propio.
BuildingBlocks.Web.ActorTypeAuthorization.ClosedOfficePortalRegistration.AddClosedOfficePortalAccess(builder.Services);

// H-05 — fuente de permisos de la Capa 2. Revienta al arrancar si hay endpoints con
// [HasPermission] y la config no pide "Projection": el claim `perm` ya no se emite (Fase
// 7.5.10), así que en modo Jwt esos endpoints darían 403 siempre, en silencio.
builder.Services.AddUserPermissionsSource(builder.Configuration, Assembly.GetExecutingAssembly());

// RBAC Fase 4 (RBAC_Hardening_Plan.md) — resource ownership sobre ShareLink, apagado por
// default (Authorization:ResourceOwnership:Enabled). Reusa CloudStorageShareManage, permiso ya
// existente en el catalogo ("otorgar permisos elevados en links y gestionar su expiracion de
// cualquier link del tenant") como override de ownership — no hizo falta un permiso nuevo.
builder.Services.AddResourceOwnershipOptions(builder.Configuration);
builder.Services.AddOwnershipAuthorization<ShareLink>(CloudStoragePermissions.ShareManage);

// Fase C3 — 20 req/min por IP+ruta en el endpoint publico de resolucion de
// tokens: desanima enumeracion por fuerza bruta sin bloquear un uso legitimo
// (varios accesos al mismo link compartido desde la misma red).
builder.Services.AddRateLimiter(options =>
{
    options.UseTaxVisionRejectionResponse();
    options.AddPolicy(
        "share-public",
        context =>
        {
            var client = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            // Auditoría independiente post-Fase-9: la ruta CRUDA (context.Request.Path) incluye el
            // token del ShareLink — cada valor distinto abre un bucket nuevo, así que un atacante
            // enumerando tokens nunca reutiliza el mismo bucket y el límite de 20/min jamás se
            // dispara. El patrón de ruta (ej. "/storage/shares/{token}") sí es estable por endpoint
            // — mismo criterio recomendado por Microsoft para rate limiting por-endpoint. Fallback
            // a la ruta cruda solo si el endpoint no resolvió (no debería pasar acá —
            // UseRateLimiter corre después del routing implícito).
            var routeKey =
                (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText
                ?? context.Request.Path.Value?.ToLowerInvariant()
                ?? string.Empty;
            return TaxVisionRateLimitPartition.GetFixedWindowLimiter(
                partitionKey: $"{client}:{routeKey}",
                factory: _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 20,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                    AutoReplenishment = true,
                }
            );
        }
    );

    // Callbacks OAuth de Google Drive/OneDrive/Dropbox: anónimos (los visita el navegador tras el
    // consentimiento), así que se limitan por IP+ruta como los links públicos.
    options.AddPolicy(
        "provider-oauth-callback",
        context =>
        {
            var client = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            var routeKey = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? string.Empty;
            return TaxVisionRateLimitPartition.GetFixedWindowLimiter(
                partitionKey: $"{client}:{routeKey}",
                factory: _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 20,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                    AutoReplenishment = true,
                }
            );
        }
    );

    // Fotos de perfil anónimas (GET storage/avatars/{fileId}): generoso para listas largas con muchas
    // caras, pero frena a quien intente adivinar fileIds. Por IP sola: variar el fileId no abre bucket nuevo.
    options.AddPolicy(
        TaxVision.CloudStorage.Api.Controllers.PublicAvatarsController.AvatarRateLimitPolicy,
        context =>
        {
            var client = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            return TaxVisionRateLimitPartition.GetFixedWindowLimiter(
                partitionKey: $"{client}:avatars",
                factory: _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 600,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                    AutoReplenishment = true,
                }
            );
        }
    );

    // 8.2 — el "Download all (ZIP)" público arma y streamea toda la carpeta: mucho más caro que
    // resolver un token. Se le da un límite propio (6/min por IP), sin ramificar por token para
    // que un mismo atacante no lo sortee variando el token.
    options.AddPolicy(
        "share-public-zip",
        context =>
        {
            var client = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            return TaxVisionRateLimitPartition.GetFixedWindowLimiter(
                partitionKey: $"{client}:zip",
                factory: _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 6,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                    AutoReplenishment = true,
                }
            );
        }
    );
    // Canje anónimo del enlace de un solo uso del ZIP de la oficina: 6/min por IP.
    options.AddPolicy(
        TaxVision.CloudStorage.Api.Controllers.OfficeExportDownloadController.RateLimitPolicy,
        context =>
        {
            var client = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            return TaxVisionRateLimitPartition.GetFixedWindowLimiter(
                partitionKey: $"{client}:office-export",
                factory: _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 6,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                    AutoReplenishment = true,
                }
            );
        }
    );
});

// Rate limiting por tenant/usuario (Fase 4.6 del plan) — la politica nativa "zip-download" de
// arriba migro a [RateLimit("cloudstorage.i.zip_download")] via el evaluador tiered (mismo
// costo de 5/min, ver RateLimitPolicyCatalog); "share-public" queda intacta arriba porque
// protege un endpoint [AllowAnonymous] sin JWT, algo que el evaluador tiered no puede cubrir
// (ver RateLimitExempt en PublicShareController).
builder.Services.AddTaxVisionRedis(
    builder.Configuration.GetConnectionString("Redis")
        ?? throw new InvalidOperationException("ConnectionStrings:Redis is missing.")
);
builder.Services.AddSingleton<IRateCounter, RedisRateCounter>();

// Auditoria RateLimit hallazgo #2 — CloudStorage ganó un IServiceTokenAcquirer M2M dedicado
// (ver Infrastructure/RateLimiting/ServiceTokenAcquirer.cs) solo para que
// HttpPlanRateLimitReader pueda leer el catálogo de Subscription; la cuota ahora sí escala
// por plan en vez de caer siempre a NullPlanRateLimitReader/BaseQuota.
if (builder.Configuration.GetValue<bool>("RateLimit:EnforceTierQuotas"))
{
    builder.Services.AddSingleton<
        BuildingBlocks.RateLimiting.ITenantPlanCodeReader,
        BuildingBlocks.Infrastructure.RateLimiting.ScopedTenantPlanCodeReader
    >();
    builder.Services.AddSingleton<
        BuildingBlocks.RateLimiting.IPlanRateLimitReader,
        BuildingBlocks.Infrastructure.RateLimiting.ScopedPlanRateLimitReader
    >();
}
builder.Services.AddTieredRateLimiting();

// V2-F8-L02: corridas de los jobs en Redis y estado de la mensajería en internal/ops/messaging.
builder.Services.AddPlatformOps(builder.Configuration, "cloudstorage");

var rabbitUri = new Uri(
    builder.Configuration["RabbitMq:Uri"] ?? throw new InvalidOperationException("RabbitMq:Uri is missing.")
);
var minio = builder.Configuration.GetSection(MinioOptions.SectionName).Get<MinioOptions>() ?? new MinioOptions();
var clamAv = builder.Configuration.GetSection(ClamAvOptions.SectionName).Get<ClamAvOptions>() ?? new ClamAvOptions();
var minioEndpoint = HostPort.Parse(minio.Endpoint, minio.UseTls ? 443 : 9000);

builder
    .Services.AddHealthChecks()
    .AddDbContextCheck<CloudStorageDbContext>("sql-server", tags: ["ready"])
    .AddCheck("rabbitmq", new TcpEndpointHealthCheck(rabbitUri.Host, rabbitUri.Port), tags: ["ready"])
    .AddCheck("minio", new TcpEndpointHealthCheck(minioEndpoint.Host, minioEndpoint.Port), tags: ["ready"])
    .AddCheck("clamav", new TcpEndpointHealthCheck(clamAv.Host, clamAv.Port), tags: ["ready"]);

builder.Host.UseWolverine(options =>
{
    options.UseTaxVisionCodeGeneration(builder.Environment, builder.Configuration, typeof(Program).Assembly);
    options.Discovery.IncludeAssembly(typeof(InitiateUploadHandler).Assembly);
    // Consumer COMPARTIDO del kit (vive en BuildingBlocks.CustomerVisibility, fuera de .Application).
    options.Discovery.IncludeType(typeof(BuildingBlocks.CustomerVisibility.CustomerAssignmentsProjectionConsumer));
    // Consumer compartido del kit TenantTimeZones (zona de la oficina).
    options.Discovery.IncludeType(typeof(BuildingBlocks.TenantTimeZones.TenantTimeZoneProjectionConsumer));
    options.ListenForPlatformSettings();
    options.ServiceLocationPolicy = ServiceLocationPolicy.AllowedButWarn;

    var sqlConnection =
        builder.Configuration.GetConnectionString("Default")
        ?? throw new InvalidOperationException("Connection string 'Default' is missing.");

    options.UseTaxVisionRabbitMq(rabbitUri);
    options.PersistMessagesWithSqlServer(sqlConnection);
    options.Policies.UseDurableOutboxOnAllSendingEndpoints();
    options.UseEntityFrameworkCoreTransactions().WithDbContextAbstraction<IUnitOfWork, CloudStorageDbContext>();
    options.Policies.AutoApplyTransactions();
    options.UseTaxVisionDurableLocalQueues();
    options.UseTaxVisionDomainEvents();
    // Los avisos de un archivo salen en el orden del commit.
    options.LocalQueue(DomainEventDispatchExtensions.DomainEventsQueue).Sequential();

    // Cola local del escaneo (durable y con paralelismo acotado): ver ScanQueueConfiguration.
    var storageOptions =
        builder.Configuration.GetSection(CloudStorageOptions.SectionName).Get<CloudStorageOptions>()
        ?? new CloudStorageOptions();
    options.ConfigureScanQueue(storageOptions.ScanParallelism);

    // Inv. 08 F3: modo del cupo vendible para la proyección de Subscription.
    options
        .PublishMessage<BuildingBlocks.Messaging.SubscriptionIntegrationEvents.QuotaEnforcementModeChangedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");

    options.PublishMessage<FileAvailableIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<CustomerDocumentUploadedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<FileInfectedDetectedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<FileBlockedByPolicyIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<FilePendingReviewIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<FileScanFailedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<FileBlockedByDmcaTakedownIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // V2-F8-L10: aviso DMCA a la oficina dueña (lo consume Notification).
    options.PublishMessage<DmcaNoticeRecordedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<FileReinstatedFromTakedownIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<FileDeletedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<FileRestoredIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<StorageLimitExceededIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<FileAccessAuditedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<ShareLinkCreatedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // Lleva el token del enlace en claro y solo lo consume Notification: directo a su cola, no al fanout.
    options.PublishMessage<ShareLinkExternalRecipientInvitedIntegrationEvent>().ToRabbitQueue("notification-events");
    // SP-06: código cifrado del destinatario externo; solo lo consume Notification.
    options.PublishMessage<ShareRecipientCodeRequestedIntegrationEvent>().ToRabbitQueue("notification-events");
    options.PublishMessage<ShareLinkRevokedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<ShareLinkFolderItemAddedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<ShareLinkAccessedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<ShareLinkAccessDeniedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<ShareLinkExpiredIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<ShareLinkPermissionChangedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<LegalHoldPlacedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<LegalHoldLiftedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<DmcaCounterNoticeSubmittedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // X-5 — salto de borrado (dueño/carpeta/tenant no coinciden, legal hold o inexistente).
    options.PublishMessage<FileDeletionSkippedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<FileSaveRejectedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<FileHeldForQuotaIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // Avisos de espacio a la oficina: los consume Notification.
    options.PublishMessage<StorageUsageLevelReachedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<HeldFilesWaitingIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<HeldFilesSavedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<HeldRecordingsExpiringIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<CloudConnectionReviewRequiredIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // F4: External Drive suspendido, por revocar o revocado (lo avisa Notification).
    options.PublishMessage<CloudConnectionStateChangedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // Reclamo de orígenes de archivos sin declarar (FileSourceClaimReconciliationJob).
    options.PublishMessage<FileSourcesClaimRequestedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // Auditoría de operadores: la consume Auth (PlatformAuditEntries).
    options
        .PublishMessage<BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformOperatorActionRecordedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");
    // Aviso a la oficina por la vista previa de moderación: lo consume Notification.
    options.PublishMessage<ModerationPreviewAccessedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // V2-F5-L11: acuse de la purga de una oficina; lo consume Tenant.
    options
        .PublishMessage<BuildingBlocks.Messaging.TenantIntegrationEvents.TenantPurgeStepCompletedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");
    // PB-07: acuse del borrado de un cliente; lo consume Customer.
    options
        .PublishMessage<BuildingBlocks.Messaging.CustomerIntegrationEvents.CustomerErasureStepCompletedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");

    // X-5 — cola de comandos punto a punto: el job de retención de Tasks pide borrar archivos de Client Forms.
    options.ListenToRabbitQueue("cloudstorage-file-deletions").UseDurableInbox();

    options
        .ListenToRabbitQueue(
            "cloudstorage-events",
            queue =>
            {
                queue.BindExchange("taxvision-events", string.Empty);
            }
        )
        .UseDurableInbox();

    // Fase D2/D3 — cola dedicada para SaveFileRequestedIntegrationEvent publicado por
    // servicios NO-Wolverine (Node: CommunicationTranscriptWorker, luego Notification).
    // Deliberadamente separada del fanout "taxvision-events" de arriba: DefaultIncomingMessage
    // fuerza a deserializar TODO lo que llega a este listener como ese unico tipo — mezclarlo
    // con el fanout compartido rompería cada otro evento que tambien pasa por ahi. Los
    // productores Node publican directo a esta cola via el exchange default de RabbitMQ
    // (routingKey = nombre de cola), sin declarar ningun exchange propio.
    options
        .ListenToRabbitQueue("cloudstorage-external-uploads")
        .UseDurableInbox()
        .DefaultIncomingMessage<SaveFileRequestedIntegrationEvent>();

    // RBAC Fase 5 — restaura BuildingBlocks.Web.Tenancy.TenantContext dentro del scope que Wolverine
    // crea para cada handler (bus.InvokeAsync local o consumer de integration event).
    options
        .Policies.ForMessagesOfType<BuildingBlocks.Messaging.IIntegrationEvent>()
        .AddMiddleware(typeof(BuildingBlocks.Web.Tenancy.IntegrationEventTenantMiddleware));
    options.Policies.AddMiddleware(typeof(BuildingBlocks.Web.Tenancy.LocalCommandTenantMiddleware));

    options.UseTaxVisionConflictPolicy();
    options.ApplyStandardFailurePolicies();
});

builder.Services.AddTaxVisionClientIpForwarding(builder.Configuration);

var app = builder.Build();

// IP real del cliente detras de Cloudflare/Caddy/Gateway (compartido) — primer middleware.
app.UseTaxVisionClientIp();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.UseSwagger();
    app.UseSwaggerUI(options => options.SwaggerEndpoint("/openapi/v1.json", "CloudStorage API v1"));
}

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseSerilogRequestLogging();
app.UseMiddleware<ExceptionHandlingMiddleware>();
if (!app.Environment.IsDevelopment())
    app.UseHttpsRedirection();
app.UseAuthentication();

// Setea BuildingBlocks.Web.Tenancy.TenantContext desde el JWT para el HasQueryFilter global de
// CloudStorageDbContext. Va ANTES de UseAuthorization() — en modo
// Authorization:PermissionsSource=Projection, [HasPermission] resuelve el permiso con una
// consulta tenant-scoped DURANTE la evaluación de UseAuthorization();
// si el tenant se poblara después, esa consulta vería EffectiveTenantId=Guid.Empty y fallaría
// cerrado (403) para todo el mundo.
app.UseMiddleware<BuildingBlocks.Web.Tenancy.JwtTenantContextMiddleware>();

app.UseMiddleware<BuildingBlocks.Web.Session.SessionDenylistMiddleware>();

// PC-15: los 403 a un operador quedan como "Denied" en la auditoría de plataforma.
app.UsePlatformOperatorDenialAudit("CloudStorage");
app.UseAuthorization();
app.UseRateLimiter();

app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") });
app.MapControllers();
app.MapPlatformOps();
app.Run();

public partial class Program;
