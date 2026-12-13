using System.Net;
using System.Reflection;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using BuildingBlocks.Authorization;
using BuildingBlocks.Infrastructure.Caching;
using BuildingBlocks.Infrastructure.RateLimiting;
using BuildingBlocks.Infrastructure.Redis;
using BuildingBlocks.Messaging;
using BuildingBlocks.Messaging.ClientFormsIntegrationEvents;
using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using BuildingBlocks.Messaging.SignatureIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.RateLimiting;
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
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Serilog;
using StackExchange.Redis;
using TaxVision.Signature.Application.Abstractions;
using TaxVision.Signature.Application.Delivery;
using TaxVision.Signature.Application.Requests.Commands.FromForm;
using TaxVision.Signature.Application.Requests.Preparer;
using TaxVision.Signature.Application.Sealing;
using TaxVision.Signature.Application.Settings.IntegrationEvents;
using TaxVision.Signature.Domain.Requests;
using TaxVision.Signature.Infrastructure;
using TaxVision.Signature.Infrastructure.Persistence;
using Wolverine;
using Wolverine.EntityFrameworkCore;
using Wolverine.ErrorHandling;
using Wolverine.RabbitMQ;
using Wolverine.SqlServer;

var builder = WebApplication.CreateBuilder(args);

// ---------- Logging estructurado (Serilog → OTLP/Loki) ----------
// SP-19 (D-98): el token de los enlaces de firma no se escribe en los logs.
builder.Host.UseTaxVisionSerilog("signature-service", logger => logger.RedactSigningLinkTokens());

builder
    .Services.AddControllers()
    .AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()))
    .AddActorTypeAuthorization();

builder.Services.AddOpenApi();
builder.Services.AddSwaggerGen();

// ---------- BuildingBlocks (correlación + tenant context) ----------
builder.Services.AddBuildingBlocks();
builder.Services.AddTimeZoneSelfCheck();
builder.Services.AddSignatureInfrastructure(builder.Configuration);
builder.Services.AddRedisCache(builder.Configuration);

// Marca y dominio de la plataforma (Tenant). Va junto a ListenForPlatformSettings() en Wolverine.
builder.Services.AddPlatformSettings(builder.Configuration);

// Auditoría de operadores de plataforma: la Api sella el comando solo si está encendida.
builder.Services.Configure<BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformAuditOptions>(
    builder.Configuration.GetSection(
        BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformAuditOptions.SectionName
    )
);
builder.Services.AddSessionDenylist(builder.Configuration);
builder.Services.AddTaxVisionJwtAuthentication(builder.Configuration);

// Autorización por permiso ([HasPermission("signature.*")]); los admins pasan siempre.
// BuildingBlocks.ActorTypeAuthorization — Fase 3 del plan de autorización por actor type,
// reemplaza a la copia local que tenía este servicio.
builder.Services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();

// PB-07: rutas internal/*: solo token de servicio (actor_type=Service), nunca uno de operador ni de oficina.
builder
    .Services.AddAuthorizationBuilder()
    .AddPolicy("ServiceOnly", policy => policy.RequireClaim("actor_type", "Service"));

// Gate de módulo: exige que el plan del tenant habilite el módulo del permiso. El escalón se decide
// POR MÓDULO en `Authorization:ModuleGate` (ver ModuleGateSettings); un módulo fuera del escalón
// sigue en log-only. El registro valida la lista al arrancar. El lector de la proyección local
// (ITenantEntitlementModulesReader) lo registra la Infrastructure.
builder.Services.AddModuleGate(builder.Configuration);

// V2-F5-L12: el token de solo exportación de una oficina cerrada solo entra a las acciones de exportación.
builder.Services.AddClosedTenantExportAccess();

// H-05 — fuente de permisos de la Capa 2. Revienta al arrancar si hay endpoints con
// [HasPermission] y la config no pide "Projection": el claim `perm` ya no se emite (Fase
// 7.5.10), así que en modo Jwt esos endpoints darían 403 siempre, en silencio.
builder.Services.AddUserPermissionsSource(builder.Configuration, Assembly.GetExecutingAssembly());

// RBAC Fase 4 (RBAC_Hardening_Plan.md) — resource ownership sobre SignatureRequest, apagado por
// default (Authorization:ResourceOwnership:Enabled). Override: signature.request.manage.
builder.Services.AddResourceOwnershipOptions(builder.Configuration);
builder.Services.AddOwnershipAuthorization<SignatureRequest>(SignaturePermissions.RequestManage);

// Cambio de preparador / retiro: los códigos de permiso viven en la capa Api y se pasan a Application.
builder.Services.AddSingleton(
    new PreparerPermissionCodes(SignaturePermissions.SignOwn, SignaturePermissions.RequestManage)
);

// Rate limiter para endpoints públicos: 15 req/min por IP+ruta para desanimar
// enumeración/fuerza bruta de tokens.
builder.Services.AddRateLimiter(options =>
{
    // Mismo 429 que el evaluador tiered: Retry-After + body con retryAfterSeconds. Los headers
    // X-RateLimit-* quedan solo en el tiered (atados a tenant/capa, que este limiter por IP no tiene).
    options.UseTaxVisionRejectionResponse();

    options.AddPolicy(
        "public-signature",
        context =>
        {
            var client = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            // Auditoría independiente post-Fase-9: la ruta CRUDA (context.Request.Path) incluye el
            // token/id del firmante — cada valor distinto abre un bucket nuevo, así que un
            // atacante enumerando tokens nunca reutiliza el mismo bucket y el límite de 15/min
            // jamás se dispara. El patrón de ruta (ej. "/public/signature/{token}") sí es estable
            // por endpoint — mismo criterio recomendado por Microsoft para rate limiting
            // por-endpoint. Fallback a la ruta cruda solo si el endpoint no resolvió (no debería
            // pasar acá — UseRateLimiter corre después del routing implícito).
            var routeKey =
                (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText
                ?? context.Request.Path.Value?.ToLowerInvariant()
                ?? string.Empty;
            return TaxVisionRateLimitPartition.GetFixedWindowLimiter(
                partitionKey: $"{client}:{routeKey}",
                factory: _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 15,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                    AutoReplenishment = true,
                }
            );
        }
    );

    // Subida de imagen de firma (multipart, endpoint anónimo por token): más cara que un POST JSON
    // porque recibe bytes y los sube a MinIO, así que lleva su propio limiter, más estricto que el
    // genérico "public-signature". Misma partición IP+patrón-de-ruta (el token va en el path pero el
    // patrón "/{token}/signature-image" es estable, no enumerable). Un firmante legítimo sube su firma
    // una o dos veces; 8/min deja margen para reintentos sin permitir flooding de objetos.
    // F5 — descarga del documento original. Más barata que la subida pero puede dispararse varias
    // veces por sesión (el visor puede re-pedir). Misma partición IP+patrón-de-ruta. 30/min deja
    // margen razonable para la ceremonia; subir el límite abre carga en MinIO.
    options.AddPolicy(
        "public-signature-document",
        context =>
        {
            var client = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            var routeKey =
                (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText
                ?? context.Request.Path.Value?.ToLowerInvariant()
                ?? string.Empty;
            return TaxVisionRateLimitPartition.GetFixedWindowLimiter(
                partitionKey: $"{client}:{routeKey}",
                factory: _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 30,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                    AutoReplenishment = true,
                }
            );
        }
    );

    // Verificación pública de documentos: cupo de la política del catálogo, solo por IP (cualquier hash cuenta).
    var publicVerify = RateLimitPolicyCatalog.SignaturePublicVerifyByIp;
    options.AddPolicy(
        publicVerify.Name.Value,
        context =>
            TaxVisionRateLimitPartition.GetFixedWindowLimiter(
                partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                factory: _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = publicVerify.BaseQuotaPerMinute,
                    Window = TimeSpan.FromSeconds(publicVerify.WindowSeconds),
                    QueueLimit = 0,
                    AutoReplenishment = true,
                }
            )
    );

    options.AddPolicy(
        "public-signature-upload",
        context =>
        {
            var client = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            var routeKey =
                (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText
                ?? context.Request.Path.Value?.ToLowerInvariant()
                ?? string.Empty;
            return TaxVisionRateLimitPartition.GetFixedWindowLimiter(
                partitionKey: $"{client}:{routeKey}",
                factory: _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 8,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                    AutoReplenishment = true,
                }
            );
        }
    );
});

// Rate limiting por tenant/usuario (Fase 4.7 del plan) — arrancaba en cero salvo el limiter
// nativo "public-signature" de arriba (que se deja intacto, protege el unico endpoint
// genuinamente anonimo del servicio). Mismo [RateLimit]/IRateCounter tiered que ya corre en
// el resto del monorepo desde Fase 3/4.2.
builder.Services.AddTaxVisionRedis(
    builder.Configuration.GetConnectionString("Redis")
        ?? throw new InvalidOperationException("ConnectionStrings:Redis is missing.")
);
builder.Services.AddSingleton<IRateCounter, RedisRateCounter>();

// RateLimit Fase 2 — piloto Customer (Fase 6) extendido a Signature. Flag OFF por default
// (fail-open a la cuota base sin escalar, vía NullTenantPlanCodeReader/NullPlanRateLimitReader de
// AddTieredRateLimiting) hasta rollout coordinado.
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
builder.Services.AddPlatformOps(builder.Configuration, "signature");

builder.Services.AddHttpContextAccessor();
builder.Services.AddTaxVisionOpenTelemetry(builder.Configuration, "signature-service");

var rabbitUri = new Uri(
    builder.Configuration["RabbitMq:Uri"] ?? throw new InvalidOperationException("RabbitMq:Uri is missing.")
);

builder
    .Services.AddHealthChecks()
    .AddDbContextCheck<SignatureDbContext>("sql-server", tags: ["ready"])
    .AddCheck("rabbitmq", new TcpEndpointHealthCheck(rabbitUri.Host, rabbitUri.Port), tags: ["ready"]);

builder.Host.UseWolverine(options =>
{
    options.UseTaxVisionCodeGeneration(builder.Environment, builder.Configuration, typeof(Program).Assembly);
    // Descubre consumers y handlers en el assembly Application.
    options.Discovery.IncludeAssembly(typeof(TenantCreatedConsumer).Assembly);
    options.ListenForPlatformSettings();
    // P2 — consumer COMPARTIDO del kit (vive en BuildingBlocks.CustomerVisibility, fuera de .Application).
    options.Discovery.IncludeType(typeof(BuildingBlocks.CustomerVisibility.CustomerAssignmentsProjectionConsumer));
    // Zona de cada oficina: consumer compartido de TenantTimeZones, vive fuera de Application.
    options.Discovery.IncludeType(typeof(BuildingBlocks.TenantTimeZones.TenantTimeZoneProjectionConsumer));
    options.ServiceLocationPolicy = ServiceLocationPolicy.AllowedButWarn;

    var sqlConn =
        builder.Configuration.GetConnectionString("Default")
        ?? throw new InvalidOperationException("Connection string 'Default' is missing.");

    options.UseTaxVisionRabbitMq(rabbitUri);
    options.PersistMessagesWithSqlServer(sqlConn);
    options.Policies.UseDurableOutboxOnAllSendingEndpoints();
    options.UseEntityFrameworkCoreTransactions().WithDbContextAbstraction<IUnitOfWork, SignatureDbContext>();
    options.Policies.AutoApplyTransactions();
    // SIG-BB2: los comandos a handlers propios (envío automático, copias del portal) sobreviven a un reinicio.
    options.UseTaxVisionDurableLocalQueues();

    // Consume TenantCreated (inicializa settings), Customer* (proyección de clientes)
    // y File* de CloudStorage (proyección de archivos + promoción Draft → Ready).
    options
        .ListenToRabbitQueue(
            "signature-events",
            queue =>
            {
                queue.BindExchange("taxvision-events", string.Empty);
            }
        )
        .UseDurableInbox();

    // P-18 — comandos punto a punto de Tasks (crear/cancelar firma desde un formulario). Cola nombrada,
    // no fan-out: un solo consumidor. Inbox durable para idempotencia y reintentos.
    options.ListenToRabbitQueue("signature-client-form-commands").UseDurableInbox();

    // Publica los eventos propios del microservicio al exchange fan-out del ecosistema.
    options.PublishMessage<SignatureRequestCreatedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<SignatureRequestReadyForSendingIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<SignatureRequestSentIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<SignatureRequestCanceledIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<SignatureRequestExpirationExtendedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // Lleva el token del enlace en claro y solo lo consume Notification: directo a su cola, no al fanout.
    options.PublishMessage<SignerInvitedIntegrationEvent>().ToRabbitQueue("notification-events");
    options.PublishMessage<SignerConsentAcceptedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // F5 — document viewed por el firmante (semántica distinta a FirstViewed del enlace).
    options.PublishMessage<SignerDocumentViewedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // F9 — reemplazo del PDF original de un documento del borrador (audit chain).
    options.PublishMessage<SignatureDocumentReplacedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<DocumentSignedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // F7 — copia inmediata al firmar.
    options.PublishMessage<SignerPartialCopyRequestedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<SignedDocumentsDeliveryReadyIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<SignerRejectedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<SignatureRequestCompletedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<SignatureDocumentsReadyForSealingIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<SignatureDocumentSealedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<SignatureRequestSealingCompletedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<SignatureRequestSealingFailedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<SignerPinVerifiedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<SignerPinFailedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // Lleva la respuesta del reto en claro y solo lo consume Notification: directo a su cola, no al fanout.
    options.PublishMessage<SignerVerificationChallengeIssuedIntegrationEvent>().ToRabbitQueue("notification-events");
    options.PublishMessage<SignerVerificationSucceededIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<SignerVerificationFailedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<PreparerSignedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<SignaturePreparerChangedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<SignaturePreparerAttentionRequiredIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<SignatureRequestExpiredIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<SignatureLinksExpirationAssignedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<SignatureRequestPurgedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // PB-11: plazo de conservación y legal hold de la solicitud; CloudStorage protege el PDF firmado y el acta.
    options.PublishMessage<SignatureRequestRetentionChangedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // F5: envío automático desde un formulario denegado por cuota (lo avisa Notification).
    options.PublishMessage<SignatureAutoSendBlockedByQuotaIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // Lleva el token del enlace en claro y solo lo consume Notification: directo a su cola, no al fanout.
    options.PublishMessage<SignatureRequestReminderDueIntegrationEvent>().ToRabbitQueue("notification-events");
    // Fase D1 — reemplaza el HttpClient a CloudStorage para subir el sellado/certificate.
    options.PublishMessage<SaveFileRequestedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<ReassignFileOwnerRequestedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<FileSourceDeclaredIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<StorageReservationConfirmedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<StorageReservationReleasedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // Durable: se reprograma cada pocas horas mientras falten copias, y debe sobrevivir a un reinicio.
    options.PublishMessage<CreateCustomerPortalCopiesCommand>().ToLocalQueue("portal-copies").UseDurableInbox();
    // Copia de un formulario en espera de espacio: el mismo comando se reprograma aquí, también durable.
    options
        .PublishMessage<BuildingBlocks.Messaging.ClientFormsIntegrationEvents.SignatureRequestFromFormRequestedIntegrationEvent>()
        .ToLocalQueue("held-form-copies")
        .UseDurableInbox();
    // Certificados que quedaron atestiguando un sellado rechazado: borrado verificado, punto a punto como Auth/Customer/Tasks.
    options.PublishMessage<FilesDeletionRequestedIntegrationEvent>().ToRabbitQueue("cloudstorage-file-deletions");
    options.PublishMessage<SignatureSettingsUpdatedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<SignaturePlanConstraintsUpdatedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // P-18 — resultados de la creación de firma desde un formulario (hechos al fan-out, los consume Tasks).
    options.PublishMessage<SignatureRequestFromFormCreatedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<SignatureRequestFromFormFailedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // Resumen de uso de signature.requests_per_period: lo proyecta Subscription para me/usage.
    options
        .PublishMessage<BuildingBlocks.Messaging.SubscriptionIntegrationEvents.TenantUsageSummaryChangedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");
    // V2-F5-L11: acuse de la purga de una oficina; lo consume Tenant.
    options
        .PublishMessage<BuildingBlocks.Messaging.TenantIntegrationEvents.TenantPurgeStepCompletedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");
    // PB-07: acuse del borrado de un cliente; lo consume Customer.
    options
        .PublishMessage<BuildingBlocks.Messaging.CustomerIntegrationEvents.CustomerErasureStepCompletedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");
    // Inv. 08 F3: modo de la cuota de firmas para la proyección de Subscription.
    options
        .PublishMessage<BuildingBlocks.Messaging.SubscriptionIntegrationEvents.QuotaEnforcementModeChangedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");
    // Auditoría de operadores: la consume Auth (PlatformAuditEntries).
    options
        .PublishMessage<BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformOperatorActionRecordedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");

    // SIG-BB7: SignatureImageNotReadyException y SealingLockBusyException heredan de
    // DependencyNotReadyException y usan la regla de BB-7 de ApplyStandardFailurePolicies (reintento programado).
    // Las dos de abajo conservan su arreglo porque el consumidor decide en el último intento.

    // Copia de un formulario aún en vuelo: el consumer cuenta los intentos con este mismo arreglo y, en el
    // último, publica SignatureRequestFromFormFailed en vez de dejar el mensaje en la cola de errores.
    options
        .Policies.OnException<SignatureCopyNotReadyException>()
        .RetryWithCooldown(SignatureRequestFromFormRequestedConsumer.CopyWaitCooldowns);

    // Sellado con CloudStorage o MinIO caídos: reintentos largos programados (no retienen el consumidor).
    // En el último intento el consumidor ya no lanza: avisa SealingFailed y marca la solicitud.
    options.Policies.OnException<SealingTransientException>().ScheduleRetry(SealingTransientException.Cooldowns);

    options.UseTaxVisionConflictPolicy();
    options.ApplyStandardFailurePolicies();
});

// IP real del firmante detrás de Cloudflare/Caddy/Gateway — resolución uniforme compartida.
builder.Services.AddTaxVisionClientIpForwarding(builder.Configuration);

var app = builder.Build();

// La clave de los enlaces de firma se carga ya: si falta o es inválida, el contenedor no arranca (y el deploy
// lo muestra) en vez de fallar con el primer enlace que se abra.
app.Services.GetRequiredService<IRsaKeyProvider>();

// Reescribe RemoteIpAddress con la IP real del cliente (CF-Connecting-IP) ANTES de todo lo que la lea
// (logging, rate limiter, host-guard, controllers, certificado de firma).
app.UseTaxVisionClientIp();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.UseSwagger();
    app.UseSwaggerUI(options => options.SwaggerEndpoint("/openapi/v1.json", "Signature API v1"));
}

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseSerilogRequestLogging();
app.UseMiddleware<ExceptionHandlingMiddleware>();
if (!app.Environment.IsDevelopment())
    app.UseHttpsRedirection();

app.UseAuthentication();

// Middleware compartido de tenant: sella IMessageBus.TenantId para que un handler invocado vía
// bus.InvokeAsync también herede el tenant de la petición HTTP. Va ANTES de UseAuthorization() —
// en modo Projection, [HasPermission] necesita el tenant ya poblado durante su propia evaluación,
// que corre dentro de UseAuthorization().
app.UseMiddleware<BuildingBlocks.Web.Tenancy.JwtTenantContextMiddleware>();

app.UseMiddleware<BuildingBlocks.Web.Session.SessionDenylistMiddleware>();

// PC-15: los 403 a un operador quedan como "Denied" en la auditoría de plataforma.
app.UsePlatformOperatorDenialAudit("Signature");
app.UseAuthorization();
app.UseRateLimiter();

// Anti-phishing: rechaza la firma pública si el subdominio no es el dueño del token (Host↔token).
app.UseMiddleware<TaxVision.Signature.Api.Middleware.PublicSignatureHostGuardMiddleware>();

app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") });
app.MapControllers();
app.MapPlatformOps();

app.Run();

public partial class Program;
