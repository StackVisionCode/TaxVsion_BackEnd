using System.Reflection;
using System.Text.Json.Serialization;
using BuildingBlocks.Caching;
using BuildingBlocks.Infrastructure.Caching;
using BuildingBlocks.Infrastructure.RateLimiting;
using BuildingBlocks.Infrastructure.Redis;
using BuildingBlocks.Messaging;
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
using BuildingBlocks.Web.Tenancy;
using JasperFx.CodeGeneration.Model;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Serilog;
using StackExchange.Redis;
using TaxVision.Billing.Infrastructure;
using TaxVision.Billing.Infrastructure.Observability;
using TaxVision.Billing.Infrastructure.Persistence;
using Wolverine;
using Wolverine.EntityFrameworkCore;
using Wolverine.ErrorHandling;
using Wolverine.RabbitMQ;
using Wolverine.SqlServer;

var builder = WebApplication.CreateBuilder(args);

builder.Host.UseTaxVisionSerilog("billing-service");

builder
    .Services.AddControllers()
    .AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()))
    // H-01 — Capa 1 (actor type). Sin esto los 7 endpoints solo exigían "estar autenticado": un
    // CustomerPortal del propio tenant podía listar y emitir facturas.
    .AddActorTypeAuthorization();
builder.Services.AddOpenApi();
builder.Services.AddSwaggerGen();

// CP-08 (D-45): segunda barrera del token de solo exportación. Billing no tiene gate de módulo: solo el filtro.
builder.Services.Configure<Microsoft.AspNetCore.Mvc.MvcOptions>(options =>
    options.Filters.Add(new BuildingBlocks.Web.ActorTypeAuthorization.ClosedTenantExportFilter())
);

// CP-09 (D-91): el cliente de una oficina cerrada solo llega a sus facturas cobradas.
builder.Services.Configure<Microsoft.AspNetCore.Mvc.MvcOptions>(options =>
    options.Filters.Add(new BuildingBlocks.Web.ActorTypeAuthorization.ClosedOfficePortalFilter())
);

builder.Services.AddBuildingBlocks();
builder.Services.AddTimeZoneSelfCheck();

// Auditoría de operadores de plataforma: la Api sella el comando solo si está encendida.
builder.Services.Configure<BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformAuditOptions>(
    builder.Configuration.GetSection(
        BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformAuditOptions.SectionName
    )
);
builder.Services.AddBillingInfrastructure(builder.Configuration);

// RateLimit Fase 2 — CachedTenantPlanCodeReader (5 min TTL) y HttpPlanRateLimitReader (catálogo
// de Subscription, cacheado 5 min) dependen de ICacheService. Billing ya requiere
// ConnectionStrings:Redis para IRateCounter (línea abajo); AddRedisCache reutiliza esa misma
// conexión para el ICacheService compartido, mismo patrón que Tenant/Customer.
builder.Services.AddRedisCache(builder.Configuration);

// Marca y dominio de la plataforma (Tenant). Va junto a ListenForPlatformSettings() en Wolverine.
builder.Services.AddPlatformSettings(builder.Configuration);

// H-02/H-01 — revocar una sesión ahora también corta el acceso a Billing, no solo al resto.
builder.Services.AddSessionDenylist(builder.Configuration);

builder.Services.AddTaxVisionJwtAuthentication(builder.Configuration);
builder.Services.AddTaxVisionOpenTelemetry(builder.Configuration, "billing-service", BillingMetrics.MeterName);

builder.Services.Configure<AuthorizationOptions>(options =>
{
    options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
});

// Endpoints M2M internos (internal/billing/*): solo tokens de servicio. Mismo patrón que Documents/Customer.
builder
    .Services.AddAuthorizationBuilder()
    .AddPolicy("ServiceOnly", policy => policy.RequireClaim("actor_type", "Service"));

// H-01 Capa 2 — resuelve las políticas perm:* de [HasPermission("billing.*")].
builder.Services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();

// H-05 — fuente de permisos de la Capa 2. Revienta al arrancar si hay endpoints con
// [HasPermission] y la config no pide "Projection": el claim `perm` ya no se emite (Fase
// 7.5.10), así que en modo Jwt esos endpoints darían 403 siempre, en silencio.
builder.Services.AddUserPermissionsSource(builder.Configuration, Assembly.GetExecutingAssembly());

// Rate limiting por tenant/usuario (Fase 4.11 del plan) — arrancaba en cero, Billing no tenia
// ningun AddRateLimiter/EnableRateLimiting nativo ni Redis/IConnectionMultiplexer que
// preservar (los 7 endpoints son todos staff-only autenticados, sin M2M/publico/webhook).
// Mismo [RateLimit]/IRateCounter tiered que ya corre en el resto del monorepo desde Fase
// 3/4.2, mismo patron de wiring que Correspondence Fase 4.9/Subscription Fase 4.10.
builder.Services.AddTaxVisionRedis(
    builder.Configuration.GetConnectionString("Redis")
        ?? throw new InvalidOperationException("ConnectionStrings:Redis is missing.")
);
builder.Services.AddSingleton<IRateCounter, RedisRateCounter>();

// RateLimit Fase 2 — piloto Tenant/Customer extendido a Billing. Flag OFF por default (fail-open
// a la cuota base sin escalar, vía NullTenantPlanCodeReader/NullPlanRateLimitReader de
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
builder.Services.AddPlatformOps(builder.Configuration, "billing");

var rabbitUri = new Uri(
    builder.Configuration["RabbitMq:Uri"] ?? throw new InvalidOperationException("RabbitMq:Uri is missing.")
);

builder
    .Services.AddHealthChecks()
    .AddDbContextCheck<BillingDbContext>("sql-server", tags: ["ready"])
    .AddCheck("rabbitmq", new TcpEndpointHealthCheck(rabbitUri.Host, rabbitUri.Port), tags: ["ready"]);

builder.Host.UseWolverine(options =>
{
    options.UseTaxVisionCodeGeneration(builder.Environment, builder.Configuration, typeof(Program).Assembly);
    options.Discovery.IncludeAssembly(Assembly.GetExecutingAssembly());
    options.ListenForPlatformSettings();
    options.Discovery.IncludeAssembly(Assembly.Load("TaxVision.Billing.Application"));

    // P2 — consumer compartido (kit) que mantiene la proyección de asignaciones cliente↔staff desde el
    // snapshot CustomerAssignmentsChanged de Customer. Vive fuera del assembly del servicio → registro explícito.
    options.Discovery.IncludeType(typeof(BuildingBlocks.CustomerVisibility.CustomerAssignmentsProjectionConsumer));
    // Zona de cada oficina: consumer compartido de TenantTimeZones, vive fuera de Application.
    options.Discovery.IncludeType(typeof(BuildingBlocks.TenantTimeZones.TenantTimeZoneProjectionConsumer));
    // V2-F5-L11: purga de la oficina cerrada y su acuse.
    options.Discovery.IncludeType(typeof(TaxVision.Billing.Application.Purge.BillingTenantPurgeConsumer));
    // PB-07: borrado de un cliente y su acuse.
    options.Discovery.IncludeType(typeof(TaxVision.Billing.Application.Purge.BillingCustomerErasureConsumer));

    options.ServiceLocationPolicy = ServiceLocationPolicy.AllowedButWarn;

    var sqlConnection =
        builder.Configuration.GetConnectionString("Default")
        ?? throw new InvalidOperationException("Connection string 'Default' is missing.");

    options.UseTaxVisionRabbitMq(rabbitUri);
    options.PersistMessagesWithSqlServer(sqlConnection, BillingSchemas.Integration);
    options.Policies.UseDurableOutboxOnAllSendingEndpoints();
    options.UseEntityFrameworkCoreTransactions().WithDbContextAbstraction<IUnitOfWork, BillingDbContext>();
    options.Policies.AutoApplyTransactions();

    // Evento de anulación de factura → PaymentClient revoca el payable/link (fanout taxvision-events).
    // Sin esto, bus.PublishAsync lo descartaría en silencio (Billing no publicaba integración hasta ahora).
    options
        .PublishMessage<BuildingBlocks.Messaging.BillingIntegrationEvents.InvoiceVoidedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");

    options
        .PublishMessage<BuildingBlocks.Messaging.BillingIntegrationEvents.InvoicePaidIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");

    // Cualquier cambio de estado de la factura → Communication lo relaya por socket para que la lista de la oficina se
    // actualice sin recargar (billing.invoice.status_changed.v1).
    options
        .PublishMessage<BuildingBlocks.Messaging.BillingIntegrationEvents.InvoiceStatusChangedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");

    // Emisión de factura → actividad del equipo (Tenant). Sale del evento de dominio con el commit.
    options
        .PublishMessage<BuildingBlocks.Messaging.BillingIntegrationEvents.InvoiceIssuedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");

    // Cobro que no se pudo aplicar (factura anulada, desconocida, otra moneda) → UnappliedPayment.
    options
        .PublishMessage<BuildingBlocks.Messaging.BillingIntegrationEvents.InvoicePaymentRejectedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");

    // Envío de la factura al cliente → Notification la renderiza con la plantilla de Scribe y la manda.
    options
        .PublishMessage<BuildingBlocks.Messaging.BillingIntegrationEvents.InvoiceSentToCustomerIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");

    // PDF de factura adoptado o reemplazado → CloudStorage guarda su origen (biblioteca de archivos).
    options
        .PublishMessage<BuildingBlocks.Messaging.CloudStorageIntegrationEvents.FileSourceDeclaredIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");

    // Auditoría de operadores: la consume Auth (PlatformAuditEntries).
    options
        .PublishMessage<BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformOperatorActionRecordedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");
    // V2-F5-L11: acuse de la purga de la oficina (lo consume Tenant).
    options
        .PublishMessage<BuildingBlocks.Messaging.TenantIntegrationEvents.TenantPurgeStepCompletedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");
    // PB-07: acuse del borrado de un cliente (lo consume Customer).
    options
        .PublishMessage<BuildingBlocks.Messaging.CustomerIntegrationEvents.CustomerErasureStepCompletedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");

    options
        .ListenToRabbitQueue("billing-events", queue => queue.BindExchange("taxvision-events", string.Empty))
        .UseDurableInbox();

    // Asegurar el enlace de cobro (emisión y pagos parciales): cola local durable, un reinicio no lo pierde.
    options
        .PublishMessage<TaxVision.Billing.Application.Invoices.EnsureInvoicePaymentLink.EnsureInvoicePaymentLinkCommand>()
        .ToLocalQueue("billing-payment-link")
        .UseDurableInbox();

    // Reconciliar el stock de la factura en Inventory después del commit (BIL-3): cola local durable.
    options
        .PublishMessage<TaxVision.Billing.Application.Invoices.SyncInvoiceStock.SyncInvoiceStockCommand>()
        .ToLocalQueue("billing-stock-sync")
        .UseDurableInbox();

    // Restaura el TenantContext dentro del scope que Wolverine crea para cada handler: desde el
    // envelope para integration events (consumer de documents.generation.completed) y desde el
    // comando local (GenerateInvoicePdf despachado post-commit por IssueInvoice).
    options
        .Policies.ForMessagesOfType<BuildingBlocks.Messaging.IIntegrationEvent>()
        .AddMiddleware(typeof(IntegrationEventTenantMiddleware));
    options.Policies.AddMiddleware(typeof(LocalCommandTenantMiddleware));

    // BIL-3b — enlace de cobro y sync de stock: reintentos largos y guardados (5 s … 1 h) antes de la cola
    // de errores. Es por cadena, así que los demás mensajes siguen con la política estándar.
    options.Policies.Add(TaxVision.Billing.Infrastructure.Messaging.LongRetryHandlerPolicy.ForSyncCommands());

    options.UseTaxVisionConflictPolicy();
    options.ApplyStandardFailurePolicies();

    // BIL-BB1 — InvoicePaid nace del evento de dominio de la factura: se guarda con el commit del handler y su
    // handler devuelve el aviso y el PDF. En serie: los avisos salen en el orden del commit.
    options.UseTaxVisionDomainEvents();
    options.LocalQueue(DomainEventDispatchExtensions.DomainEventsQueue).Sequential();

    // BIL-BB2 — toda cola local durable: GenerateInvoicePdfCommand y los demás comandos posteriores a la
    // emisión quedan en wolverine_incoming_envelopes con el commit y sobreviven a un reinicio.
    options.UseTaxVisionDurableLocalQueues();
});

builder.Services.AddTaxVisionClientIpForwarding(builder.Configuration);

var app = builder.Build();

// IP real del cliente detras de Cloudflare/Caddy/Gateway (compartido) — primer middleware.
app.UseTaxVisionClientIp();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().AllowAnonymous();
    app.UseSwagger();
    app.UseSwaggerUI(options => options.SwaggerEndpoint("/openapi/v1.json", "Billing API v1"));
}

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseSerilogRequestLogging();
app.UseMiddleware<ExceptionHandlingMiddleware>();
if (!app.Environment.IsDevelopment())
    app.UseHttpsRedirection();
app.UseAuthentication();
app.UseMiddleware<JwtTenantContextMiddleware>();
app.UseMiddleware<BuildingBlocks.Web.Session.SessionDenylistMiddleware>();

// PC-15: los 403 a un operador quedan como "Denied" en la auditoría de plataforma.
app.UsePlatformOperatorDenialAudit("Billing");
app.UseAuthorization();

app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") })
    .AllowAnonymous();
app.MapControllers();
app.MapPlatformOps();

app.Run();

public partial class Program { }
