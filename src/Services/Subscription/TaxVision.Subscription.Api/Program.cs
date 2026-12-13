using System.Reflection;
using System.Text.Json.Serialization;
using BuildingBlocks.Infrastructure.Caching;
using BuildingBlocks.Infrastructure.RateLimiting;
using BuildingBlocks.Infrastructure.Redis;
using BuildingBlocks.Messaging;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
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
using Microsoft.Extensions.Options;
using Serilog;
using StackExchange.Redis;
using TaxVision.Subscription.Api.Bootstrap;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Catalog.Revisions;
using TaxVision.Subscription.Application.Seats.Commands.StartSeatReactivationCheckout;
using TaxVision.Subscription.Application.Subscriptions.Commands.ChangePlan;
using TaxVision.Subscription.Infrastructure;
using TaxVision.Subscription.Infrastructure.Catalog;
using TaxVision.Subscription.Infrastructure.Configuration;
using TaxVision.Subscription.Infrastructure.Observability;
using TaxVision.Subscription.Infrastructure.Persistence;
using TaxVision.Subscription.Infrastructure.Scheduling;
using Wolverine;
using Wolverine.EntityFrameworkCore;
using Wolverine.ErrorHandling;
using Wolverine.RabbitMQ;
using Wolverine.SqlServer;

var builder = WebApplication.CreateBuilder(args);

// ---------- Logging estructurado (Serilog → OTLP/Loki) ----------
builder.Host.UseTaxVisionSerilog("subscription-service");

builder
    .Services.AddControllers()
    .AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()))
    .AddActorTypeAuthorization();

builder.Services.AddOpenApi();
builder.Services.AddSwaggerGen();

// ---------- BuildingBlocks (correlación + tenant context) ----------
builder.Services.AddBuildingBlocks();
builder.Services.AddTimeZoneSelfCheck();
builder.Services.AddSubscriptionInfrastructure(builder.Configuration);
builder.Services.Configure<SubscriptionCatalogOptions>(builder.Configuration.GetSection("Subscription"));

// Auditoría de operadores de plataforma: la Api sella el comando solo si está encendida.
builder.Services.Configure<PlatformAuditOptions>(builder.Configuration.GetSection(PlatformAuditOptions.SectionName));
builder.Services.AddTaxVisionJwtAuthentication(builder.Configuration);
builder.Services.AddTaxVisionOpenTelemetry(
    builder.Configuration,
    "subscription-service",
    SubscriptionMetrics.MeterName
);
builder.Services.AddSingleton<ISubscriptionMetrics, SubscriptionMetrics>();
builder.Services.AddRedisCache(builder.Configuration);
builder.Services.AddSessionDenylist(builder.Configuration);

// Jobs de renovacion/expiracion. Cada uno es independiente: renovar la
// suscripcion base no renueva seats ni add-ons, y viceversa (ver diseno §34).
builder.Services.AddHostedService<TenantSubscriptionRenewalJob>();
builder.Services.AddHostedService<SubscriberMigrationJob>();
builder.Services.AddHostedService<PriceMigrationJob>();
builder.Services.AddHostedService<SeatRenewalJob>();
builder.Services.AddHostedService<AddOnRenewalJob>();
builder.Services.AddHostedService<TrialExpirationJob>();
builder.Services.AddHostedService<SubscriptionExpirationJob>();
builder.Services.AddHostedService<OverdueRenewalSuspensionJob>();

// CP-03 (D-12): avisos y cierre de las oficinas que cancelaron o no pagan.
builder.Services.AddHostedService<OfficeClosureJob>();
builder.Services.AddHostedService<SeatExpirationJob>();
builder.Services.AddHostedService<AddOnExpirationJob>();
builder.Services.AddHostedService<RenewalNotificationJob>();
builder.Services.AddHostedService<SubscriptionDiscountJob>();
builder.Services.AddHostedService<EntitlementOverrideExpiryJob>();
builder.Services.AddHostedService<SeatCheckoutReconciliationJob>();

// Los seeders del catálogo solo actúan contra una base vacía; este pone al día la que YA existe:
// publica versión nueva del plan (+ recálculo masivo) y retira los add-ons que no se ofrecen.
// Compara antes de actuar — ver el doc-comment, ReviseModules no es idempotente.
builder.Services.AddHostedService<SubscriptionCatalogReconciler>();
builder.Services.AddHostedService<CatalogRevisionFollowUpStarter>();
builder.Services.AddHostedService<AddOnCheckoutReconciliationJob>();
builder.Services.AddHostedService<SubscriptionRenewalCheckoutReconciliationJob>();
builder.Services.Configure<SeatReactivationOptions>(
    builder.Configuration.GetSection(SeatReactivationOptions.SectionName)
);
builder.Services.Configure<CheckoutIntentExpirationOptions>(
    builder.Configuration.GetSection(CheckoutIntentExpirationOptions.SectionName)
);
builder.Services.AddHostedService<CheckoutIntentExpirationJob>();

// A6 — anti-entropía del corte por facturación: re-anuncia el estado ACTUAL para que Auth converja
// tras un evento perdido. Su primer tick es inmediato, así que también reconcilia al arrancar.
builder.Services.AddHostedService<SubscriptionAccessReconciliationJob>();

// SUB-4 — anti-entropía de entitlements: a diario (y al arrancar) encola el recálculo de cada tenant; solo sube
// la revisión y avisa si el snapshot cambió.
builder.Services.Configure<EntitlementSnapshotReconciliationOptions>(
    builder.Configuration.GetSection(EntitlementSnapshotReconciliationOptions.SectionName)
);
builder.Services.AddHostedService<EntitlementSnapshotReconciliationJob>();

// Retención administrativa del cobro: a diario (y al arrancar) aplica el estado de Tenant si se perdió un evento.
builder.Services.AddHostedService<AdministrativeStatusReconciliationJob>();

// V2-F6-L09: foto mensual del MRR del mes cerrado; idempotente por mes.
builder.Services.Configure<MrrSnapshotOptions>(builder.Configuration.GetSection(MrrSnapshotOptions.SectionName));
builder.Services.AddHostedService<MrrSnapshotJob>();

// Los downgrades agendados (PendingDowngrade) los aplica TenantSubscriptionRenewalJob mismo,
// justo antes de facturar la renovación — no hay un job separado.

// Solo llamadas service-to-service pasan esta policy. No se expone vía gateway público.
builder
    .Services.AddAuthorizationBuilder()
    .AddPolicy("ServiceOnly", policy => policy.RequireClaim("actor_type", "Service"));

builder.Services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();

// H-05 — fuente de permisos de la Capa 2. Revienta al arrancar si hay endpoints con
// [HasPermission] y la config no pide "Projection": el claim `perm` ya no se emite (Fase
// 7.5.10), así que en modo Jwt esos endpoints darían 403 siempre, en silencio.
builder.Services.AddUserPermissionsSource(builder.Configuration, Assembly.GetExecutingAssembly());

// Rate limiting por tenant/usuario (Fase 4.10 del plan) — arrancaba en cero, Subscription no
// tenia ningun AddRateLimiter/EnableRateLimiting nativo que preservar (los 5 endpoints exentos
// son D-category publicos sin limiter previo o M2M-only, ver doc-comment de
// RateLimitPolicyCatalog). AddRedisCache ya registra IDistributedCache pero no
// IConnectionMultiplexer — IRateCounter lo necesita directo, mismo patron que
// Signature/Correspondence.
builder.Services.AddTaxVisionRedis(
    builder.Configuration.GetConnectionString("Redis")
        ?? throw new InvalidOperationException("ConnectionStrings:Redis is missing.")
);
builder.Services.AddSingleton<IRateCounter, RedisRateCounter>();

// RateLimit Fase 2 — mismo piloto que Customer (Fase 6)/Tenant (Fase 2.1)/Connectors. Flag OFF
// por default (fail-open a la cuota base sin escalar, vía NullTenantPlanCodeReader/
// NullPlanRateLimitReader de AddTieredRateLimiting) hasta rollout coordinado.
//
// Auditoría RateLimit hallazgo #2 — IPlanRateLimitReader ya no cae en Null acá: Subscription
// resuelve su propio catálogo de PlanRateLimits directo (ScopedDirectPlanRateLimitReader, sin
// HTTP/M2M circular — ver AddRateLimitTierQuotas en SubscriptionInfrastructure.DependencyInjection).
if (builder.Configuration.GetValue<bool>("RateLimit:EnforceTierQuotas"))
{
    builder.Services.AddSingleton<
        BuildingBlocks.RateLimiting.ITenantPlanCodeReader,
        BuildingBlocks.Infrastructure.RateLimiting.ScopedTenantPlanCodeReader
    >();
    builder.Services.AddSingleton<
        BuildingBlocks.RateLimiting.IPlanRateLimitReader,
        TaxVision.Subscription.Infrastructure.RateLimiting.ScopedDirectPlanRateLimitReader
    >();
}
builder.Services.AddTieredRateLimiting();

// V2-F8-L02: corridas de los jobs en Redis y estado de la mensajería en internal/ops/messaging.
builder.Services.AddPlatformOps(builder.Configuration, "subscription");

var rabbitUri = new Uri(
    builder.Configuration["RabbitMq:Uri"] ?? throw new InvalidOperationException("RabbitMq:Uri is missing.")
);

// La cadena trae opciones (`,password=`): HostPort toma solo host y puerto.
var redisEndpoint = HostPort.Parse(builder.Configuration.GetConnectionString("Redis") ?? "localhost:6379", 6379);

builder
    .Services.AddHealthChecks()
    .AddDbContextCheck<SubscriptionDbContext>("sql-server", tags: ["ready"])
    .AddCheck("rabbitmq", new TcpEndpointHealthCheck(rabbitUri.Host, rabbitUri.Port), tags: ["ready"])
    .AddCheck("redis", new TcpEndpointHealthCheck(redisEndpoint.Host, redisEndpoint.Port), tags: ["ready"]);

builder.Host.UseWolverine(options =>
{
    options.UseTaxVisionCodeGeneration(builder.Environment, builder.Configuration, typeof(Program).Assembly);
    options.Discovery.IncludeAssembly(typeof(ChangePlanHandler).Assembly);
    // Zona de cada oficina: consumer compartido de TenantTimeZones, vive fuera de Application.
    options.Discovery.IncludeType(typeof(BuildingBlocks.TenantTimeZones.TenantTimeZoneProjectionConsumer));
    options.ServiceLocationPolicy = ServiceLocationPolicy.AllowedButWarn;

    var sqlConn =
        builder.Configuration.GetConnectionString("Default")
        ?? throw new InvalidOperationException("Connection string 'Default' is missing.");

    options.UseTaxVisionRabbitMq(rabbitUri);
    options.PersistMessagesWithSqlServer(sqlConn);
    options.Policies.UseDurableOutboxOnAllSendingEndpoints();
    options.UseEntityFrameworkCoreTransactions().WithDbContextAbstraction<IUnitOfWork, SubscriptionDbContext>();
    options.Policies.AutoApplyTransactions();

    // Eventos publicados hacia Auth (límites), CloudStorage, Communication y demás
    // servicios. TenantEntitlementsChangedIntegrationEvent es el único evento de "algo
    // cambió en la suscripción" — reemplaza a los antiguos Activated/PlanChanged/
    // Suspended/SeatsPurchased (retirados en la fase de cleanup).
    options.PublishMessage<TenantEntitlementsChangedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<SubscriptionSeatSuspendedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<SubscriptionSeatReactivatedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // CAT-F5.2 — Admin editó el catálogo (plan/add-on). Communication lo relaya como socket broadcast
    // `catalog.changed` a todos los frontends conectados para que refetcheen GET /subscription/plans.
    // Exchange dedicado: observado en vivo que publicar al fanout compartido 'taxvision-events'
    // ensucia los consumers .NET (CloudStorage, Auth, etc.) con "No known handler". El evento es
    // broadcast platform-wide y solo Communication (Node) lo escucha para refetch socket; aislarlo
    // en 'taxvision-catalog' deja a los otros servicios tranquilos.
    options.PublishMessage<CatalogChangedIntegrationEvent>().ToRabbitExchange("taxvision-catalog");
    options.PublishMessage<ModuleCategoryChangedIntegrationEvent>().ToRabbitExchange("taxvision-catalog");
    // Proyectado en PaymentApp para decidir off-session vs flow manual.
    options.PublishMessage<TenantBillingPreferenceChangedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<AddOnActivatedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<AddOnCancelledIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<AddOnPrerequisiteLostIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // V2-F5-L11: acuse de la purga de una oficina.
    options
        .PublishMessage<BuildingBlocks.Messaging.TenantIntegrationEvents.TenantPurgeStepCompletedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");
    options.PublishMessage<SubscriptionRenewalDueIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<SubscriptionPlanChangeDueIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<SeatRenewalDueIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<AddOnRenewalDueIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<SubscriptionRenewalUpcomingIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<SubscriptionDiscountEndingIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<SeatRenewalUpcomingIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // PayFlow (Fase 16) — publicado por InternalSubscriptionActivationController.
    options.PublishMessage<SubscriptionActivatedForOnboardingIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // Cambios de estado del ciclo de vida (Suspended/Expired/
    // recuperación). Auth los consume para bloquear/desbloquear acceso (Fase 2) y notificar (Fase 3). Sin
    // esta ruta Wolverine lo entregaría solo in-process y Auth nunca se enteraría — el bloqueo y los
    // emails quedarían muertos en silencio en producción.
    options.PublishMessage<TenantSubscriptionStatusChangedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<OfficeClosureNoticeDueIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<OfficeClosureDueIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<RenewalChargesSupersededIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // Un correo por cada cobro automático de renovación fallido: Auth le pone destinatario y enlace.
    options.PublishMessage<RenewalChargeFailedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // PRC-01: un aviso por oficina cuando una migración agenda un precio nuevo; lo consume el correo de aviso.
    options.PublishMessage<SubscriptionPriceChangeScheduledIntegrationEvent>().ToRabbitExchange("taxvision-events");

    // Cancelación y expiración de intents hosted-checkout. Sin esta ruta los consumidores (notificación,
    // audit, reconcile cross-service) nunca se enteran y las compras canceladas quedan huérfanas.
    options.PublishMessage<SeatCheckoutCancelledIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<SeatCheckoutExpiredIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<AddOnCheckoutCancelledIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<AddOnCheckoutExpiredIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<SubscriptionRenewalCheckoutCancelledIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<SubscriptionRenewalCheckoutExpiredIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<PlanChangeUpgradeCancelledIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<PlanChangeUpgradeExpiredIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // Auditoría de operadores: la consume Auth (PlatformAuditEntries).
    options.PublishMessage<PlatformOperatorActionRecordedIntegrationEvent>().ToRabbitExchange("taxvision-events");

    // Consume TenantCreated (alta de suscripción trial).
    options
        .ListenToRabbitQueue(
            "subscription-events",
            queue =>
            {
                queue.BindExchange("taxvision-events", string.Empty);
            }
        )
        .UseDurableInbox();

    options.UseTaxVisionConflictPolicy();
    options.ApplyStandardFailurePolicies();

    // Eventos de dominio de TenantSubscription: se guardan con el commit del handler (o de la unidad del job) y
    // su handler devuelve TenantSubscriptionStatusChanged. En serie: los avisos salen en el orden del commit.
    options.UseTaxVisionDomainEvents();
    options.LocalQueue(DomainEventDispatchExtensions.DomainEventsQueue).Sequential();

    // Toda cola local durable: RecalculateEntitlementsCommand (y sus abanicos) publicado desde un handler o
    // un job queda en el outbox con el commit y sobrevive a un reinicio.
    options.UseTaxVisionDurableLocalQueues();

    // RBAC Fase 5 — restaura BuildingBlocks.Web.Tenancy.TenantContext dentro del scope que Wolverine
    // crea para cada handler (bus.InvokeAsync local o consumer de integration event).
    options
        .Policies.ForMessagesOfType<BuildingBlocks.Messaging.IIntegrationEvent>()
        .AddMiddleware(typeof(BuildingBlocks.Web.Tenancy.IntegrationEventTenantMiddleware));
    options.Policies.AddMiddleware(typeof(BuildingBlocks.Web.Tenancy.LocalCommandTenantMiddleware));
});

builder.Services.AddTaxVisionClientIpForwarding(builder.Configuration);

var app = builder.Build();

// IP real del cliente detras de Cloudflare/Caddy/Gateway (compartido) — primer middleware.
app.UseTaxVisionClientIp();

await using (var seedScope = app.Services.CreateAsyncScope())
{
    var seedServices = seedScope.ServiceProvider;
    var seedDb = seedServices.GetRequiredService<SubscriptionDbContext>();
    var catalogOptions = seedServices.GetRequiredService<IOptions<SubscriptionCatalogOptions>>().Value;
    var seedLogger = seedServices.GetRequiredService<ILogger<SubscriptionCatalogReconciler>>();
    await SubscriptionModuleCatalogSeeder.SeedAsync(seedDb, catalogOptions, seedLogger, CancellationToken.None);
    await SubscriptionPlanCatalogSeeder.SeedAsync(seedDb, CancellationToken.None);
    await SubscriptionAddOnCatalogSeeder.SeedAsync(seedDb, CancellationToken.None);
    await SubscriptionSeatPricingSeeder.SeedAsync(seedDb, CancellationToken.None);
}

// D3 / R14: revisiones del catálogo, una sola vez, antes de atender tráfico. Si una falla, el servicio no arranca.
await app
    .Services.GetRequiredService<ICatalogRevisionRunner>()
    .RunAsync(CatalogRevisionCatalog.All, CancellationToken.None);

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.UseSwagger();
    app.UseSwaggerUI(options => options.SwaggerEndpoint("/openapi/v1.json", "Subscription API v1"));
}

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseSerilogRequestLogging();
app.UseMiddleware<ExceptionHandlingMiddleware>();
if (!app.Environment.IsDevelopment())
    app.UseHttpsRedirection();
app.UseAuthentication();

// Resuelve el tenant solo del claim tenant_id del JWT verificado. Va antes de
// UseAuthorization: en modo Projection, [HasPermission] consulta una proyección tenant-scoped
// durante su propia evaluación, que corre dentro de UseAuthorization().
app.UseMiddleware<BuildingBlocks.Web.Tenancy.JwtTenantContextMiddleware>();

app.UseMiddleware<BuildingBlocks.Web.Session.SessionDenylistMiddleware>();

// PC-15: los 403 a un operador quedan como "Denied" en la auditoría de plataforma.
app.UsePlatformOperatorDenialAudit("Subscription");
app.UseAuthorization();

app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") });
app.MapControllers();
app.MapPlatformOps();

app.Run();

public partial class Program;
