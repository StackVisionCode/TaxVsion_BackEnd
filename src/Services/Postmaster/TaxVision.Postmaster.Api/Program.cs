using System.Reflection;
using System.Text.Json.Serialization;
using BuildingBlocks.Infrastructure.Caching;
using BuildingBlocks.Messaging;
using BuildingBlocks.Messaging.EmailIntegrationEvents;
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
using BuildingBlocks.Web.Security;
using BuildingBlocks.Web.Session;
using JasperFx.CodeGeneration.Model;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Serilog;
using TaxVision.Postmaster.Api.Jobs;
using TaxVision.Postmaster.Application;
using TaxVision.Postmaster.Application.Common;
using TaxVision.Postmaster.Infrastructure;
using TaxVision.Postmaster.Infrastructure.Persistence;
using Wolverine;
using Wolverine.EntityFrameworkCore;
using Wolverine.ErrorHandling;
using Wolverine.RabbitMQ;
using Wolverine.SqlServer;

var builder = WebApplication.CreateBuilder(args);

// ---------- Logging ----------
builder.Host.UseTaxVisionSerilog("postmaster-service");

// ---------- MVC + JSON ----------
builder
    .Services.AddControllers()
    .AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()))
    .AddActorTypeAuthorization();

builder.Services.AddOpenApi();
builder.Services.AddSwaggerGen();

// ---------- BuildingBlocks + Infrastructure + Auth + OTEL ----------
builder.Services.AddBuildingBlocks();
builder.Services.AddTimeZoneSelfCheck();

// Auditoría de operadores de plataforma: la Api sella el comando solo si está encendida.
builder.Services.Configure<BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformAuditOptions>(
    builder.Configuration.GetSection(
        BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformAuditOptions.SectionName
    )
);
builder.Services.AddPostmasterInfrastructure(builder.Configuration);
builder.Services.AddRedisCache(builder.Configuration);

// Marca y dominio de la plataforma (Tenant). Va junto a ListenForPlatformSettings() en Wolverine.
builder.Services.AddPlatformSettings(builder.Configuration);
builder.Services.AddSessionDenylist(builder.Configuration);
builder.Services.AddTaxVisionJwtAuthentication(builder.Configuration);
builder.Services.AddTaxVisionOpenTelemetry(builder.Configuration, "postmaster-service");

// Autorización por permiso ([HasPermission("postmaster.*")]); los admins pasan siempre.
// BuildingBlocks.ActorTypeAuthorization — Fase 3 del plan de autorización por actor type,
// reemplaza a la copia local que tenía este servicio.
builder.Services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();

// Gate de módulo: exige que el plan del tenant habilite el módulo del permiso. El escalón se decide
// POR MÓDULO en `Authorization:ModuleGate` (ver ModuleGateSettings); un módulo fuera del escalón
// sigue en log-only. El registro valida la lista al arrancar. El lector de la proyección local
// (ITenantEntitlementModulesReader) lo registra la Infrastructure.
BuildingBlocks.Web.ActorTypeAuthorization.ModuleGateRegistration.AddModuleGate(builder.Services, builder.Configuration);

// H-05 — fuente de permisos de la Capa 2. Revienta al arrancar si hay endpoints con
// [HasPermission] y la config no pide "Projection": el claim `perm` ya no se emite (Fase
// 7.5.10), así que en modo Jwt esos endpoints darían 403 siempre, en silencio.
builder.Services.AddUserPermissionsSource(builder.Configuration, Assembly.GetExecutingAssembly());

// RateLimit Fase 2 — piloto Customer (Fase 6) extendido a Postmaster. Flag OFF por default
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

// Fase 4.4 del plan de rate limiting — IConnectionMultiplexer/IRateCounter ya están registrados en
// AddPostmasterInfrastructure (F26, sostienen RedisEmailProviderRateLimiter/postmaster.k.dispatch),
// así que acá solo se conecta el evaluador de políticas [RateLimit] para la capa HTTP.
builder.Services.AddTieredRateLimiting();

// V2-F8-L02: corridas de los jobs en Redis y estado de la mensajería en internal/ops/messaging.
builder.Services.AddPlatformOps(builder.Configuration, "postmaster");

// M2M interno (D3 Compose Fase 5) — solo Correspondence (u otro microservicio backend), nunca un
// usuario humano. Mismo patrón que Connectors (claim actor_type=Service emitido por Auth vía
// client_credentials).
builder
    .Services.AddAuthorizationBuilder()
    .AddPolicy("ServiceOnly", policy => policy.RequireClaim("actor_type", "Service"));

// Fase 4 — limpieza horaria de reservas de idempotencia expiradas.
builder.Services.AddHostedService<IdempotencyCleanupJob>();
builder.Services.AddHostedService<UnmatchedDeliveryFeedbackCleanupJob>();
builder.Services.AddHostedService<DemoProspectSendRetentionJob>();
builder.Services.AddHostedService<ProviderPayloadRetentionJob>();
builder.Services.AddHostedService<DeliveryFeedbackReconciliationJob>();

// ---------- Health checks ----------
var rabbitUri = new Uri(
    builder.Configuration["RabbitMq:Uri"] ?? throw new InvalidOperationException("RabbitMq:Uri is missing.")
);

builder
    .Services.AddHealthChecks()
    .AddDbContextCheck<PostmasterDbContext>("sql-server", tags: ["ready"])
    .AddCheck("rabbitmq", new TcpEndpointHealthCheck(rabbitUri.Host, rabbitUri.Port), tags: ["ready"]);

builder.Host.UseWolverine(options =>
{
    options.UseTaxVisionCodeGeneration(builder.Environment, builder.Configuration, typeof(Program).Assembly);
    options.Discovery.IncludeAssembly(typeof(AssemblyMarker).Assembly);
    options.ListenForPlatformSettings();
    options.ServiceLocationPolicy = ServiceLocationPolicy.AllowedButWarn;

    var sqlConn =
        builder.Configuration.GetConnectionString("Default")
        ?? throw new InvalidOperationException("Connection string 'Default' is missing.");

    options.UseTaxVisionRabbitMq(rabbitUri);
    options.PersistMessagesWithSqlServer(sqlConn);
    options.Policies.UseDurableOutboxOnAllSendingEndpoints();
    options.UseEntityFrameworkCoreTransactions().WithDbContextAbstraction<IUnitOfWork, PostmasterDbContext>();
    options.Policies.AutoApplyTransactions();

    // Email por encima del cupo del provider: se reprograma tras la espera del limiter (con jitter) en
    // vez de gastar los 3 reintentos estándar de 1/5/15 s. Va antes de la política estándar: gana la
    // primera regla que matchea.
    options
        .Policies.OnException<EmailRateLimitedException>()
        .CustomAction(
            (_, lifecycle, ex) =>
                new ValueTask(
                    lifecycle.ReScheduleAsync(
                        DateTimeOffset.UtcNow.Add(((EmailRateLimitedException)ex).NextAttemptDelay())
                    )
                ),
            "Reschedule an email that is over the provider quota"
        );

    options.UseTaxVisionConflictPolicy();
    options.ApplyStandardFailurePolicies();

    // PMS-07: los avisos de envío a Notification salen de SentMessage por la cola domain-events, en orden de commit.
    // La cola solo avisa: el envío y su registro no pasan por aquí.
    options.UseTaxVisionDomainEvents();
    options.LocalQueue(DomainEventDispatchExtensions.DomainEventsQueue).Sequential();
    options.UseTaxVisionDurableLocalQueues();

    // PMS-01: el paso de envío va por una cola local durable; su sobre se confirma con la reserva y el
    // SentMessage, y sobrevive a un reinicio.
    options
        .LocalQueueFor<TaxVision.Postmaster.Application.Sending.Commands.DispatchSentMessage.DispatchSentMessageCommand>()
        .UseDurableInbox();

    // RBAC Fase 5 — restaura BuildingBlocks.Web.Tenancy.TenantContext dentro del scope que Wolverine
    // crea para cada handler (bus.InvokeAsync local o consumer de integration event).
    options
        .Policies.ForMessagesOfType<BuildingBlocks.Messaging.IIntegrationEvent>()
        .AddMiddleware(typeof(BuildingBlocks.Web.Tenancy.IntegrationEventTenantMiddleware));
    options.Policies.AddMiddleware(typeof(BuildingBlocks.Web.Tenancy.LocalCommandTenantMiddleware));

    // Fase 3.5 — ningún handler la publica todavía (llega en Fase 5 vía el consumer), pero se
    // declara ya para que el binding exista en Rabbit desde el arranque.
    options
        .PublishMessage<PostmasterEmailDeliveryProviderNotConfiguredIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");

    // Bug real encontrado en auditoría: NotificationsEmailSendRequestedConsumer publica estos
    // 3 eventos de callback de entrega, pero nunca tuvieron ruta registrada -- Wolverine los
    // descartaba silenciosamente y Notification nunca se enteraba de si un email se entregó,
    // falló o fue suprimido (mismo patrón de bug ya encontrado 3 veces en Auth/CloudStorage).
    options.PublishMessage<PostmasterEmailDeliverySucceededIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<PostmasterEmailDeliveryFailedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<PostmasterEmailDeliverySuppressedIntegrationEvent>().ToRabbitExchange("taxvision-events");

    // Estado real de entrega (avisos del proveedor): solo cuando cambia, nunca por cada evento repetido.
    options.PublishMessage<PostmasterEmailDeliveredIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<PostmasterEmailDeliveryBouncedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<PostmasterEmailComplainedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<PostmasterEmailEngagementIntegrationEvent>().ToRabbitExchange("taxvision-events");

    // Rebotes y entregas de correos del CRM: Correspondence los muestra en la conversación.
    options
        .PublishMessage<PostmasterCorrespondenceDeliveryFeedbackIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");

    // Auditoría de operadores: la consume Auth (PlatformAuditEntries).
    options
        .PublishMessage<BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformOperatorActionRecordedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");

    // V2-F5-L11: acuse de la purga de una oficina; lo consume Tenant.
    options
        .PublishMessage<BuildingBlocks.Messaging.TenantIntegrationEvents.TenantPurgeStepCompletedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");

    // D-82 (PB-07): acuse del borrado de un cliente (lo consume Customer).
    options
        .PublishMessage<BuildingBlocks.Messaging.CustomerIntegrationEvents.CustomerErasureStepCompletedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");

    // El consumer de notifications.email_send_requested.v1 se agrega en Fase 5.
    // La cola/binding se declara ya en Fase 1 para que exista en Rabbit desde el arranque.
    options
        .ListenToRabbitQueue(
            "postmaster-events",
            queue =>
            {
                queue.BindExchange("taxvision-events", string.Empty);
            }
        )
        .UseDurableInbox();
});

builder.Services.AddTaxVisionClientIpForwarding(builder.Configuration);

var app = builder.Build();

// Buzón dev: se resuelve al arrancar para fijar la ruta absoluta y avisar si Enabled=true fuera de Development.
app.Services.GetRequiredService<TaxVision.Postmaster.Infrastructure.DevMailbox.DevMailboxWriter>();

// IP real del cliente detras de Cloudflare/Caddy/Gateway (compartido) — primer middleware.
app.UseTaxVisionClientIp();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.UseSwagger();
    app.UseSwaggerUI(c => c.SwaggerEndpoint("/openapi/v1.json", "Postmaster API v1"));
}

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseSerilogRequestLogging();
app.UseMiddleware<ExceptionHandlingMiddleware>();

if (!app.Environment.IsDevelopment())
{
    app.UseHttpsRedirection();
}

app.UseAuthentication();

// Middleware compartido que resuelve el tenant SOLO del claim tenant_id del JWT verificado
// (nunca de un header sin validar). Va ANTES de UseAuthorization() — en modo Projection,
// [HasPermission] necesita el tenant ya poblado durante su propia evaluación, que corre
// dentro de UseAuthorization().
app.UseMiddleware<BuildingBlocks.Web.Tenancy.JwtTenantContextMiddleware>();

app.UseMiddleware<BuildingBlocks.Web.Session.SessionDenylistMiddleware>();

// PC-15: los 403 a un operador quedan como "Denied" en la auditoría de plataforma.
app.UsePlatformOperatorDenialAudit("Postmaster");
app.UseAuthorization();

app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") });

app.MapControllers();
app.MapPlatformOps();

app.Run();

public partial class Program;
