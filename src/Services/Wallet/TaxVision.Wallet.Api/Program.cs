using System.Reflection;
using System.Text.Json.Serialization;
using BuildingBlocks.Infrastructure.Caching;
using BuildingBlocks.Infrastructure.RateLimiting;
using BuildingBlocks.Infrastructure.Redis;
using BuildingBlocks.Messaging;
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
using TaxVision.Wallet.Api;
using TaxVision.Wallet.Application;
using TaxVision.Wallet.Infrastructure;
using TaxVision.Wallet.Infrastructure.Persistence;
using Wolverine;
using Wolverine.EntityFrameworkCore;
using Wolverine.RabbitMQ;
using Wolverine.SqlServer;

var builder = WebApplication.CreateBuilder(args);

// ---------- Logging ----------
builder.Host.UseTaxVisionSerilog("wallet-service");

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
builder.Services.AddWalletInfrastructure(builder.Configuration);

// Marca y dominio de la plataforma (Tenant). Va junto a ListenForPlatformSettings() en Wolverine.
builder.Services.AddPlatformSettings(builder.Configuration);
builder.Services.AddRedisCache(builder.Configuration);
builder.Services.AddSessionDenylist(builder.Configuration);
builder.Services.AddTaxVisionJwtAuthentication(builder.Configuration);
builder.Services.AddTaxVisionOpenTelemetry(builder.Configuration, "wallet-service");

// SEC-M1.e — policy ServiceOnly para endpoints internal M2M (InternalWalletTopUpsController).
// El PermissionPolicyProvider hereda de DefaultAuthorizationPolicyProvider, así que la policy
// registrada acá cae al base y se resuelve correctamente para los [Authorize(Policy = "ServiceOnly")].
builder
    .Services.AddAuthorizationBuilder()
    .AddPolicy("ServiceOnly", policy => policy.RequireClaim("actor_type", "Service"));

// Autorización por permiso ([HasPermission("wallet.view")]); los admins pasan siempre.
builder.Services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();

// Gate de módulo: exige que el plan del tenant habilite el módulo del permiso. El escalón se decide
// POR MÓDULO en `Authorization:ModuleGate`; un módulo fuera del escalón sigue en log-only. El lector
// de la proyección local (ITenantEntitlementModulesReader) lo registra la Infrastructure.
BuildingBlocks.Web.ActorTypeAuthorization.ModuleGateRegistration.AddModuleGate(builder.Services, builder.Configuration);

// Fuente de permisos de la Capa 2. Revienta al arrancar si hay endpoints con [HasPermission] y la
// config no pide "Projection": el claim `perm` ya no se emite, así que en modo Jwt esos endpoints
// darían 403 siempre, en silencio.
builder.Services.AddUserPermissionsSource(builder.Configuration, Assembly.GetExecutingAssembly());

// Rate limiting por tenant/usuario — mismo [RateLimit]/IRateCounter tiered del resto del monorepo.
builder.Services.AddTaxVisionRedis(
    builder.Configuration.GetConnectionString("Redis")
        ?? throw new InvalidOperationException("ConnectionStrings:Redis is missing.")
);
builder.Services.AddSingleton<IRateCounter, RedisRateCounter>();

// RateLimit — tier-aware quotas. Flag OFF por default (fail-open a la cuota base) hasta conectar los
// lectores reales.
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
builder.Services.AddPlatformOps(builder.Configuration, "wallet");

// ---------- Health checks ----------
var rabbitUri = new Uri(
    builder.Configuration["RabbitMq:Uri"] ?? throw new InvalidOperationException("RabbitMq:Uri is missing.")
);

builder
    .Services.AddHealthChecks()
    .AddDbContextCheck<WalletDbContext>("sql-server", tags: ["ready"])
    .AddCheck("rabbitmq", new TcpEndpointHealthCheck(rabbitUri.Host, rabbitUri.Port), tags: ["ready"]);

builder.Host.UseWolverine(options =>
{
    options.UseTaxVisionCodeGeneration(builder.Environment, builder.Configuration, typeof(Program).Assembly);
    options.Discovery.IncludeAssembly(typeof(AssemblyMarker).Assembly);
    // V2-F5-L11: purga de la oficina cerrada y su acuse.
    options.Discovery.IncludeType(typeof(TaxVision.Wallet.Application.Purge.WalletTenantPurgeConsumer));

    options.ServiceLocationPolicy = ServiceLocationPolicy.AllowedButWarn;

    var sqlConn =
        builder.Configuration.GetConnectionString("Default")
        ?? throw new InvalidOperationException("Connection string 'Default' is missing.");

    options.UseTaxVisionRabbitMq(rabbitUri);
    options.PersistMessagesWithSqlServer(sqlConn);
    options.Policies.UseDurableOutboxOnAllSendingEndpoints();
    options.UseEntityFrameworkCoreTransactions().WithDbContextAbstraction<IUnitOfWork, WalletDbContext>();
    options.Policies.AutoApplyTransactions();

    options.ApplyWalletFailureRules();
    options.UseTaxVisionConflictPolicy();
    options.ApplyStandardFailurePolicies();

    // Eventos de dominio del monedero: se guardan con el commit del handler y su handler devuelve
    // WalletBalanceChanged. En serie: los avisos salen en el orden del commit.
    options.UseTaxVisionDomainEvents();
    options.LocalQueue(DomainEventDispatchExtensions.DomainEventsQueue).Sequential();

    // PUBLICADOS (guardrail 13) — un PublishMessage<T> por CADA evento de integración que Wallet publica.
    // Sin esto, bus.PublishAsync no tiene ruta y el evento se pierde (Notes no publicaba ninguno).
    options
        .PublishMessage<BuildingBlocks.Messaging.WalletIntegrationEvents.WalletTopUpDueIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");
    options
        .PublishMessage<BuildingBlocks.Messaging.WalletIntegrationEvents.WalletBalanceChangedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");
    // Respuesta a una solicitud genérica de crédito/reversa de otro servicio (sin M2M): misma referencia opaca.
    options
        .PublishMessage<BuildingBlocks.Messaging.WalletIntegrationEvents.WalletCreditAppliedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");
    // Saldo bajo y recarga automática: Notification avisa a quien tenga wallet.manage.
    options
        .PublishMessage<BuildingBlocks.Messaging.WalletIntegrationEvents.WalletLowBalanceIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");
    options
        .PublishMessage<BuildingBlocks.Messaging.WalletIntegrationEvents.WalletAutoRechargeSucceededIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");
    options
        .PublishMessage<BuildingBlocks.Messaging.WalletIntegrationEvents.WalletAutoRechargePausedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");
    options
        .PublishMessage<BuildingBlocks.Messaging.WalletIntegrationEvents.WalletAutoRechargeDailyLimitReachedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");
    // PW-09: monedero congelado por deuda (recarga reembolsada o disputada).
    options
        .PublishMessage<BuildingBlocks.Messaging.WalletIntegrationEvents.WalletFrozenIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");
    // PW-15: aviso de suba de precios.
    options
        .PublishMessage<BuildingBlocks.Messaging.WalletIntegrationEvents.WalletPriceIncreaseScheduledIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");
    options
        .PublishMessage<BuildingBlocks.Messaging.WalletIntegrationEvents.WalletPriceIncreaseCancelledIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");
    // V2-F5-L11: acuse de la purga de la oficina (lo consume Tenant).
    options
        .PublishMessage<BuildingBlocks.Messaging.TenantIntegrationEvents.TenantPurgeStepCompletedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");
    // Auditoría de operadores: la consume Auth (PlatformAuditEntries).
    options
        .PublishMessage<BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformOperatorActionRecordedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");

    // Zona de cada oficina: consumer compartido de TenantTimeZones, vive fuera de Application.
    options.Discovery.IncludeType(typeof(BuildingBlocks.TenantTimeZones.TenantTimeZoneProjectionConsumer));
    // Marca de la plataforma (texto del consentimiento de la recarga automática).
    options.ListenForPlatformSettings();

    // RBAC — restaura BuildingBlocks.Web.Tenancy.TenantContext dentro del scope que Wolverine crea
    // para cada handler (bus.InvokeAsync local o consumer de integration event).
    options
        .Policies.ForMessagesOfType<IIntegrationEvent>()
        .AddMiddleware(typeof(BuildingBlocks.Web.Tenancy.IntegrationEventTenantMiddleware));
    options.Policies.AddMiddleware(typeof(BuildingBlocks.Web.Tenancy.LocalCommandTenantMiddleware));

    // Cola propia desde el arranque (F1) — el binding queda listo en Rabbit; Wallet consume eventos
    // de RBAC/RateLimit desde el esqueleto, y los de cobro (top-up/PEP) a partir de F2/F3.
    options
        .ListenToRabbitQueue("wallet-events", queue => queue.BindExchange("taxvision-events", string.Empty))
        .UseDurableInbox();
});

builder.Services.AddTaxVisionClientIpForwarding(builder.Configuration);

var app = builder.Build();

// IP real del cliente detras de Cloudflare/Caddy/Gateway (compartido) — primer middleware.
app.UseTaxVisionClientIp();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.UseSwagger();
    app.UseSwaggerUI(c => c.SwaggerEndpoint("/openapi/v1.json", "Wallet API v1"));
}

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseSerilogRequestLogging();
app.UseMiddleware<ExceptionHandlingMiddleware>();

if (!app.Environment.IsDevelopment())
{
    app.UseHttpsRedirection();
}

app.UseAuthentication();

// RBAC — el tenant se resuelve SOLO del claim tenant_id del JWT verificado. Va ANTES de
// UseAuthorization(): en modo Projection, [HasPermission] necesita el tenant ya poblado durante su
// propia evaluación, que corre dentro de UseAuthorization().
app.UseMiddleware<BuildingBlocks.Web.Tenancy.JwtTenantContextMiddleware>();

app.UseMiddleware<BuildingBlocks.Web.Session.SessionDenylistMiddleware>();

// PC-15: los 403 a un operador quedan como "Denied" en la auditoría de plataforma.
app.UsePlatformOperatorDenialAudit("Wallet");
app.UseAuthorization();

app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") });

app.MapControllers();
app.MapPlatformOps();

app.Run();

public partial class Program;
