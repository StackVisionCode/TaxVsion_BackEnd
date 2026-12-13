using System.Reflection;
using System.Text.Json.Serialization;
using BuildingBlocks.Infrastructure.Caching;
using BuildingBlocks.Infrastructure.RateLimiting;
using BuildingBlocks.Infrastructure.Redis;
using BuildingBlocks.Messaging;
using BuildingBlocks.Messaging.CampaignsIntegrationEvents;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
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
using StackExchange.Redis;
using TaxVision.Campaigns.Application;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Infrastructure;
using TaxVision.Campaigns.Infrastructure.Messaging;
using TaxVision.Campaigns.Infrastructure.Persistence;
using Wolverine;
using Wolverine.EntityFrameworkCore;
using Wolverine.RabbitMQ;
using Wolverine.SqlServer;

var builder = WebApplication.CreateBuilder(args);

// ---------- Logging ----------
builder.Host.UseTaxVisionSerilog("campaigns-service");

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
builder.Services.AddCampaignsInfrastructure(builder.Configuration);
builder.Services.AddRedisCache(builder.Configuration);
builder.Services.AddSessionDenylist(builder.Configuration);
builder.Services.AddTaxVisionJwtAuthentication(builder.Configuration);
builder.Services.AddTaxVisionOpenTelemetry(builder.Configuration, "campaigns-service");

// Autorización por permiso ([HasPermission("campaigns.manage")]); los admins pasan siempre.
builder.Services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();

// Gate de módulo: exige que el plan del tenant habilite el módulo del permiso. El escalón se decide
// POR MÓDULO en `Authorization:ModuleGate` (ver ModuleGateSettings); un módulo fuera del escalón
// sigue en log-only. El registro valida la lista al arrancar. El lector de la proyección local
// (ITenantEntitlementModulesReader) lo registra la Infrastructure.
BuildingBlocks.Web.ActorTypeAuthorization.ModuleGateRegistration.AddModuleGate(builder.Services, builder.Configuration);

// Fuente de permisos de la Capa 2 (modo Projection). Requiere Authorization:PermissionsSource=Projection
// + IUserPermissionsProjectionReader registrado (proyección local en Infrastructure) + IMemoryCache.
builder.Services.AddMemoryCache();
builder.Services.AddUserPermissionsSource(builder.Configuration, Assembly.GetExecutingAssembly());

// Rate limiting por tenant/usuario.
builder.Services.AddTaxVisionRedis(
    builder.Configuration.GetConnectionString("Redis")
        ?? throw new InvalidOperationException("ConnectionStrings:Redis is missing.")
);
builder.Services.AddSingleton<IRateCounter, RedisRateCounter>();

// Tier-aware quotas. Flag OFF por default (fail-open a la cuota base sin escalar, vía los readers Null
// de AddTieredRateLimiting); con RateLimit:EnforceTierQuotas se enchufan los lectores reales
// (proyección local de PlanCode + catálogo de Subscription), registrados en AddRateLimitTierQuotas.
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
builder.Services.AddPlatformOps(builder.Configuration, "campaigns");

// ---------- Health checks ----------
var rabbitUri = new Uri(
    builder.Configuration["RabbitMq:Uri"] ?? throw new InvalidOperationException("RabbitMq:Uri is missing.")
);

builder
    .Services.AddHealthChecks()
    .AddDbContextCheck<CampaignsDbContext>("sql-server", tags: ["ready"])
    .AddCheck("rabbitmq", new TcpEndpointHealthCheck(rabbitUri.Host, rabbitUri.Port), tags: ["ready"]);

builder.Host.UseWolverine(options =>
{
    options.UseTaxVisionCodeGeneration(builder.Environment, builder.Configuration, typeof(Program).Assembly);
    options.Discovery.IncludeAssembly(typeof(AssemblyMarker).Assembly);

    // P2 — consumer compartido (kit) que mantiene la proyección de asignaciones cliente↔staff desde el
    // snapshot CustomerAssignmentsChanged de Customer. Vive fuera del assembly del servicio → registro explícito.
    options.Discovery.IncludeType(typeof(BuildingBlocks.CustomerVisibility.CustomerAssignmentsProjectionConsumer));
    // Zona de cada oficina: consumer compartido de TenantTimeZones, vive fuera de Application.
    options.Discovery.IncludeType(typeof(BuildingBlocks.TenantTimeZones.TenantTimeZoneProjectionConsumer));

    options.ServiceLocationPolicy = ServiceLocationPolicy.AllowedButWarn;

    var sqlConn =
        builder.Configuration.GetConnectionString("Default")
        ?? throw new InvalidOperationException("Connection string 'Default' is missing.");

    var rabbit = options.UseTaxVisionRabbitMq(rabbitUri);
    options.PersistMessagesWithSqlServer(sqlConn);
    options.Policies.UseDurableOutboxOnAllSendingEndpoints();
    options.UseEntityFrameworkCoreTransactions().WithDbContextAbstraction<IUnitOfWork, CampaignsDbContext>();
    options.Policies.AutoApplyTransactions();

    options.UseTaxVisionConflictPolicy();
    options.ApplyStandardFailurePolicies();
    options.Policies.Add(
        new WalletReleaseRetryPolicy(
            builder.Configuration.GetSection(WalletReleaseRetryOptions.SectionName).Get<WalletReleaseRetryOptions>()
                ?? new WalletReleaseRetryOptions()
        )
    );

    // BB-1: los eventos del run salen con su transacción y sus handlers devuelven los avisos. En serie, para que
    // run.started y run.completed salgan en el orden del commit.
    options.UseTaxVisionDomainEvents();
    options.LocalQueue(DomainEventDispatchExtensions.DomainEventsQueue).Sequential();

    // BB-2: lo que entra a una cola local sobrevive a un reinicio.
    options.UseTaxVisionDurableLocalQueues();

    // PUBLICADOS (guardrail 13) — un PublishMessage<T> por CADA evento que se publica; sin esta línea
    // Wolverine descarta el evento en silencio (nunca sale del outbox). Contrato dispatch/result +
    // ciclo de vida del run (BuildingBlocks.Messaging.CampaignsIntegrationEvents).
    // PB3: cada unidad va a su carril por un exchange directo (clave = canal), nunca al fanout, que la copiaba a
    // todas las colas (la de OTP y resets incluida). Las colas de los carriles y la de resultados se declaran
    // también aquí: lo publicado antes de que arranque su consumidor espera en su cola.
    options
        .PublishMessagesToRabbitMqExchange<CampaignDispatchRequestedIntegrationEvent>(
            "campaigns-dispatch",
            dispatch => dispatch.Channel
        )
        .ExchangeType(ExchangeType.Direct);
    foreach (var channel in new[] { "Email", "Push", "InApp" })
        rabbit.BindExchange("campaigns-dispatch", ExchangeType.Direct).ToQueue("notification-campaigns", channel);
    rabbit.BindExchange("campaigns-dispatch", ExchangeType.Direct).ToQueue("sms-campaigns", "Sms");
    options.PublishMessage<CampaignDispatchResultIntegrationEvent>().ToRabbitExchange("campaigns-results");
    options.PublishMessage<CampaignRunStartedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<CampaignRunCompletedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // Retiro sin sucesor elegible (D-6): agendados pausados; Notification avisa a los admins.
    options
        .PublishMessage<CampaignSchedulesPausedOnOffboardingIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");
    // PW-06: campaña agendada en pausa por falta de saldo; Notification avisa a la oficina.
    options.PublishMessage<CampaignSchedulePausedNoFundsIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // Campaña vencida con la oficina sin campañas: en pausa hasta que la confirmen; Notification avisa.
    options.PublishMessage<CampaignScheduleMissedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // PB2: consumo de la cuota de Push e In-App (Subscription lo proyecta en me/usage) y aviso del 80/100 %.
    options.PublishMessage<TenantUsageSummaryChangedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<CampaignChannelQuotaThresholdReachedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // Modo de los cupos de Push e In-App para Subscription (al arrancar y al cambiar la política).
    options
        .PublishMessage<BuildingBlocks.Messaging.SubscriptionIntegrationEvents.QuotaEnforcementModeChangedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");
    // Auditoría de operadores: la consume Auth (PlatformAuditEntries).
    options
        .PublishMessage<BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformOperatorActionRecordedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");
    // V2-F5-L11: acuse de la purga de una oficina.
    options
        .PublishMessage<BuildingBlocks.Messaging.TenantIntegrationEvents.TenantPurgeStepCompletedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");
    // PB-07: acuse del borrado de un cliente (lo consume Customer).
    options
        .PublishMessage<BuildingBlocks.Messaging.CustomerIntegrationEvents.CustomerErasureStepCompletedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");

    // Restaura BuildingBlocks.Web.Tenancy.TenantContext dentro del scope que Wolverine crea por handler.
    options
        .Policies.ForMessagesOfType<IIntegrationEvent>()
        .AddMiddleware(typeof(BuildingBlocks.Web.Tenancy.IntegrationEventTenantMiddleware));
    options.Policies.AddMiddleware(typeof(BuildingBlocks.Web.Tenancy.LocalCommandTenantMiddleware));

    // Cola propia desde el arranque (aunque todavía no haya consumers) — mismo patrón que Notes/Scribe.
    options
        .ListenToRabbitQueue("campaigns-events", queue => queue.BindExchange("taxvision-events", string.Empty))
        .UseDurableInbox();

    // PB3: los resultados de los ejecutores llegan por su propio exchange.
    options
        .ListenToRabbitQueue("campaigns-results", queue => queue.BindExchange("campaigns-results"))
        .UseDurableInbox();

    // El ejecutor loopback de prueba recibe las unidades de todos los canales en la cola propia.
    if (builder.Configuration.GetValue<bool>("Campaigns:LoopbackExecutor:Enabled"))
    {
        foreach (var channel in Enum.GetNames<CampaignChannel>().Where(name => name != nameof(CampaignChannel.None)))
            rabbit.BindExchange("campaigns-dispatch", ExchangeType.Direct).ToQueue("campaigns-events", channel);
    }
});

builder.Services.AddTaxVisionClientIpForwarding(builder.Configuration);

var app = builder.Build();

// IP real del cliente detras de Cloudflare/Caddy/Gateway (compartido) — primer middleware.
app.UseTaxVisionClientIp();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.UseSwagger();
    app.UseSwaggerUI(c => c.SwaggerEndpoint("/openapi/v1.json", "Campaigns API v1"));
}

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseSerilogRequestLogging();
app.UseMiddleware<ExceptionHandlingMiddleware>();

if (!app.Environment.IsDevelopment())
{
    app.UseHttpsRedirection();
}

app.UseAuthentication();

// El tenant se resuelve SOLO del claim tenant_id del JWT verificado. ANTES de UseAuthorization().
app.UseMiddleware<BuildingBlocks.Web.Tenancy.JwtTenantContextMiddleware>();

app.UseMiddleware<BuildingBlocks.Web.Session.SessionDenylistMiddleware>();

// PC-15: los 403 a un operador quedan como "Denied" en la auditoría de plataforma.
app.UsePlatformOperatorDenialAudit("Campaigns");
app.UseAuthorization();

app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") });

app.MapControllers();
app.MapPlatformOps();

app.Run();

public partial class Program;
