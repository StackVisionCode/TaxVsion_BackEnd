using System.Reflection;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using BuildingBlocks.Infrastructure.Caching;
using BuildingBlocks.Infrastructure.RateLimiting;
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
using Microsoft.AspNetCore.RateLimiting;
using Serilog;
using TaxVision.PaymentClient.Api.Common;
using TaxVision.PaymentClient.Application.TenantPaymentConfigs.Commands.CreateTenantPaymentConfig;
using TaxVision.PaymentClient.Infrastructure;
using TaxVision.PaymentClient.Infrastructure.Observability;
using TaxVision.PaymentClient.Infrastructure.Persistence;
using TaxVision.PaymentClient.Infrastructure.Scheduling;
using Wolverine;
using Wolverine.EntityFrameworkCore;
using Wolverine.ErrorHandling;
using Wolverine.RabbitMQ;
using Wolverine.SqlServer;

var builder = WebApplication.CreateBuilder(args);

// ---------- Logging estructurado (Serilog → OTLP/Loki) ----------
builder.Host.UseTaxVisionSerilog("payment-client-service");

builder
    .Services.AddControllers()
    .AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()))
    .AddActorTypeAuthorization();

builder.Services.AddOpenApi();
builder.Services.AddSwaggerGen();

// ---------- BuildingBlocks (correlación + tenant context) ----------
builder.Services.AddBuildingBlocks();
builder.Services.AddTimeZoneSelfCheck();

// Auditoría de operadores de plataforma: la Api sella el comando solo si está encendida.
builder.Services.Configure<BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformAuditOptions>(
    builder.Configuration.GetSection(
        BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformAuditOptions.SectionName
    )
);
builder.Services.AddPaymentClientInfrastructure(builder.Configuration);

// Base pública para componer la URL estable de facturas (la embebe Billing en el PDF).
builder
    .Services.AddOptions<TaxVision.PaymentClient.Api.Common.PaymentClientPublicOptions>()
    .Bind(builder.Configuration.GetSection(TaxVision.PaymentClient.Api.Common.PaymentClientPublicOptions.SectionName));
builder.Services.AddSingleton<
    TaxVision.PaymentClient.Application.Abstractions.Payments.IPaymentWebhookUrlBuilder,
    TaxVision.PaymentClient.Api.Common.LinkGeneratorPaymentWebhookUrlBuilder
>();
builder.Services.AddSessionDenylist(builder.Configuration);
builder.Services.AddTaxVisionJwtAuthentication(builder.Configuration);
builder.Services.AddTaxVisionOpenTelemetry(
    builder.Configuration,
    "payment-client-service",
    PaymentClientMetrics.MeterName
);
builder.Services.AddRedisCache(builder.Configuration);

// Marca y dominio de la plataforma (Tenant). Va junto a ListenForPlatformSettings() en Wolverine.
builder.Services.AddPlatformSettings(builder.Configuration);

// Rate limiting tiered por tenant/usuario (Fase 4.14 del plan). IConnectionMultiplexer ya está
// registrado desde Infrastructure/DependencyInjection.cs (RedisDistributedLockFactory) — a
// diferencia de PaymentApp/Auth, PaymentClient no tenía IRateCounter registrado por ninguna
// fase previa, así que se agrega acá igual que Tenant/Billing/Correspondence/Notification/
// Customer/CloudStorage/Subscription/Scribe/Signature (Fase 3/4.x del plan).
builder.Services.AddSingleton<IRateCounter, RedisRateCounter>();

// Auditoria RateLimit hallazgo #2 — PaymentClient ganó un IServiceTokenAcquirer M2M dedicado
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
builder.Services.AddPlatformOps(builder.Configuration, "paymentclient");

// Autorización por permiso ([HasPermission("payment_client.*")]); los admins pasan siempre.
// BuildingBlocks.ActorTypeAuthorization — Fase 3 del plan de autorización por actor type,
// reemplaza a la copia local que tenía este servicio.
builder.Services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();

// Endpoint M2M interno (internal/payables): no basta con "es un servicio" — exige el scope
// específico además del actor type. La audiencia taxvision-payments ya la valida el JWT
// (Jwt__ValidAudiences__1). Así, un token de OTRO servicio (p. ej. taxvision-documents) no puede
// consumir este endpoint aunque también sea actor_type=Service. El service-token emite cada scope
// como claim "scope" (JwtTokenGenerator.GenerateScopedServiceToken). PermissionPolicyProvider delega
// los nombres no-"perm:" al provider por defecto, así que esta policy con nombre se resuelve normal.
builder
    .Services.AddAuthorizationBuilder()
    .AddPolicy(
        "CreatePaymentLinksService",
        policy =>
        {
            policy.RequireAuthenticatedUser();
            policy.RequireClaim("actor_type", "Service");
            policy.RequireClaim("scope", "payments.links.create");
        }
    );

// H-05 — fuente de permisos de la Capa 2. Revienta al arrancar si hay endpoints con
// [HasPermission] y la config no pide "Projection": el claim `perm` ya no se emite (Fase
// 7.5.10), así que en modo Jwt esos endpoints darían 403 siempre, en silencio.
builder.Services.AddUserPermissionsSource(builder.Configuration, Assembly.GetExecutingAssembly());

// Rate limiter para /webhooks/* y /checkout/*: 1000 req/min por IP (§28.4/§K.1 del diseño) —
// deja pasar reintentos legítimos del provider y tráfico normal de checkout sin abrir la
// puerta a un flood.
builder.Services.AddRateLimiter(options =>
{
    options.UseTaxVisionRejectionResponse();
    options.AddPolicy(
        "webhooks",
        context =>
        {
            var client = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            return TaxVisionRateLimitPartition.GetFixedWindowLimiter(
                partitionKey: client,
                factory: _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 1000,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                    AutoReplenishment = true,
                }
            );
        }
    );

    // Mismo límite que "webhooks" (1000/min/IP) para /checkout/*: también es anónimo/sin JWT,
    // el token del link es la única prueba de posesión — nombre distinto solo por claridad
    // semántica, no cambia el comportamiento.
    options.AddPolicy(
        "public",
        context =>
        {
            var client = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            return TaxVisionRateLimitPartition.GetFixedWindowLimiter(
                partitionKey: client,
                factory: _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 1000,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                    AutoReplenishment = true,
                }
            );
        }
    );
});

// Expira PaymentLinks Active cuyo ExpiresAtUtc ya venció (§F.5).
builder.Services.AddHostedService<PaymentLinkExpirationJob>();

// Cobra cuotas de payment plans (§H.4): schedules Pending vencidos cada hora, retries diarios.
builder.Services.AddHostedService<TenantRecurringExecutionJob>();
builder.Services.AddHostedService<TenantRecurringRetryJob>();
builder.Services.AddHostedService<WebhookPayloadRetentionJob>();

// Pagos atascados en Processing/RequiresAction sin webhook: le pregunta al proveedor y aplica su estado.
builder.Services.AddHostedService<StuckPaymentReconciliationJob>();

// Registros automáticos de webhook que quedaron Pending sin comando: los re-encola (o los da por fallidos).
builder.Services.AddHostedService<PendingWebhookSetupSweepJob>();

var rabbitUri = new Uri(
    builder.Configuration["RabbitMq:Uri"] ?? throw new InvalidOperationException("RabbitMq:Uri is missing.")
);

// La cadena trae opciones (`,password=`): HostPort toma solo host y puerto.
var redisEndpoint = HostPort.Parse(builder.Configuration.GetConnectionString("Redis") ?? "localhost:6379", 6379);

builder
    .Services.AddHealthChecks()
    .AddDbContextCheck<PaymentClientDbContext>("sql-server", tags: ["ready"])
    .AddCheck("rabbitmq", new TcpEndpointHealthCheck(rabbitUri.Host, rabbitUri.Port), tags: ["ready"])
    .AddCheck("redis", new TcpEndpointHealthCheck(redisEndpoint.Host, redisEndpoint.Port), tags: ["ready"]);

builder.Host.UseWolverine(options =>
{
    options.UseTaxVisionCodeGeneration(builder.Environment, builder.Configuration, typeof(Program).Assembly);
    options.Discovery.IncludeAssembly(typeof(CreateTenantPaymentConfigCommand).Assembly);
    options.ListenForPlatformSettings();
    // Registro explícito del consumer de "factura anulada" (revoca el payable/link). La discovery por
    // assembly a veces omite consumers de clase estática (bug real visto en otros servicios).
    options.Discovery.IncludeType(
        typeof(TaxVision.PaymentClient.Application.Payables.IntegrationEvents.InvoiceVoidedConsumer)
    );
    // Mismo motivo: sin este registro una factura pagada seguiría acuñando links de checkout.
    options.Discovery.IncludeType(
        typeof(TaxVision.PaymentClient.Application.Payables.IntegrationEvents.InvoicePaidConsumer)
    );
    options.ServiceLocationPolicy = ServiceLocationPolicy.AllowedButWarn;

    var sqlConn =
        builder.Configuration.GetConnectionString("Default")
        ?? throw new InvalidOperationException("Connection string 'Default' is missing.");

    options.UseTaxVisionRabbitMq(rabbitUri);
    options.PersistMessagesWithSqlServer(sqlConn);
    options.Policies.UseDurableOutboxOnAllSendingEndpoints();
    options.UseEntityFrameworkCoreTransactions().WithDbContextAbstraction<IUnitOfWork, PaymentClientDbContext>();
    options.Policies.AutoApplyTransactions();

    // Consume TenantCreated/TenantStatusChanged (proyección local) del exchange fan-out.
    options
        .ListenToRabbitQueue(
            "payment-client-events",
            queue =>
            {
                queue.BindExchange("taxvision-events", string.Empty);
            }
        )
        .UseDurableInbox();

    // Fase 3: routing explícito del "pago exitoso" al fanout compartido (guardrail #13). PaymentClient
    // no declaraba routing saliente, así que sin esto el evento nunca llegaba a Billing (que escucha el
    // fanout). Billing lo consume (InvoicePaymentSucceededConsumer) para marcar la factura Paid.
    options
        .PublishMessage<BuildingBlocks.Messaging.PaymentClientIntegrationEvents.TenantPaymentSucceededIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");
    // PW-13: reembolsos y disputas del proveedor de la oficina → Billing descuenta de la factura.
    options
        .PublishMessage<BuildingBlocks.Messaging.PaymentClientIntegrationEvents.TenantPaymentReversedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");
    options
        .PublishMessage<BuildingBlocks.Messaging.PaymentClientIntegrationEvents.PayoutFailedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");
    options
        .PublishMessage<BuildingBlocks.Messaging.PaymentClientIntegrationEvents.TenantConnectAccountRestrictedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");
    options
        .PublishMessage<BuildingBlocks.Messaging.PaymentClientIntegrationEvents.TenantConnectAccountOnboardingRequiredIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");
    // Auditoría de operadores: la consume Auth (PlatformAuditEntries).
    options
        .PublishMessage<BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformOperatorActionRecordedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");
    // V2-F5-L11: acuse de la purga de una oficina; lo consume Tenant.
    options
        .PublishMessage<BuildingBlocks.Messaging.TenantIntegrationEvents.TenantPurgeStepCompletedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");

    // Registro automático del webhook: cola local DURABLE (el comando queda en SQL; los reintentos
    // programados también sobreviven a un reinicio).
    options
        .PublishMessage<TaxVision.PaymentClient.Application.TenantPaymentConfigs.Commands.RegisterTenantPaymentWebhook.RegisterTenantPaymentWebhookCommand>()
        .ToLocalQueue("payment-client-webhook-setup")
        .UseDurableInbox();

    // RBAC Fase 5 — restaura BuildingBlocks.Web.Tenancy.TenantContext dentro del scope que Wolverine
    // crea para cada handler (bus.InvokeAsync local o consumer de integration event).
    options
        .Policies.ForMessagesOfType<BuildingBlocks.Messaging.IIntegrationEvent>()
        .AddMiddleware(typeof(BuildingBlocks.Web.Tenancy.IntegrationEventTenantMiddleware));
    options.Policies.AddMiddleware(typeof(BuildingBlocks.Web.Tenancy.LocalCommandTenantMiddleware));

    options.UseTaxVisionConflictPolicy();
    options.ApplyStandardFailurePolicies();

    // Eventos de dominio de TenantPayment: se guardan con el commit del handler y su handler devuelve la señal
    // "pagado". En serie: los avisos salen en el orden del commit.
    options.UseTaxVisionDomainEvents();
    options.LocalQueue(DomainEventDispatchExtensions.DomainEventsQueue).Sequential();

    // Toda cola local durable: lo publicado a un handler propio queda en el outbox con el commit.
    options.UseTaxVisionDurableLocalQueues();
});

builder.Services.AddTaxVisionClientIpForwarding(builder.Configuration);

var app = builder.Build();

// IP real del cliente detras de Cloudflare/Caddy/Gateway (compartido) — primer middleware.
app.UseTaxVisionClientIp();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.UseSwagger();
    app.UseSwaggerUI(options => options.SwaggerEndpoint("/openapi/v1.json", "PaymentClient API v1"));
}

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseSerilogRequestLogging();
app.UseMiddleware<ExceptionHandlingMiddleware>();
if (!app.Environment.IsDevelopment())
    app.UseHttpsRedirection();
app.UseAuthentication();

// RBAC Fase 5 — reemplaza la copia local (no sellaba IMessageBus.TenantId, así que un handler
// invocado vía bus.InvokeAsync nunca heredaba el tenant de la petición HTTP). RBAC Fase 7 hotfix
// (2026-07-22): va ANTES de UseAuthorization() — en modo Projection, [HasPermission] necesita el
// tenant ya poblado durante su propia evaluación, que corre dentro de UseAuthorization().
app.UseMiddleware<BuildingBlocks.Web.Tenancy.JwtTenantContextMiddleware>();

app.UseMiddleware<BuildingBlocks.Web.Session.SessionDenylistMiddleware>();

// PC-15: los 403 a un operador quedan como "Denied" en la auditoría de plataforma.
app.UsePlatformOperatorDenialAudit("PaymentClient");
app.UseAuthorization();
app.UseRateLimiter();
app.UseMiddleware<TenantStatusGateMiddleware>();

app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") });
app.MapControllers();
app.MapPlatformOps();

app.Run();

public partial class Program;
