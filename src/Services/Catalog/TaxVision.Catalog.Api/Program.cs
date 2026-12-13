using System.Reflection;
using System.Text.Json.Serialization;
using BuildingBlocks.Infrastructure.Caching;
using BuildingBlocks.Infrastructure.Redis;
using BuildingBlocks.Messaging;
using BuildingBlocks.Messaging.CatalogIntegrationEvents;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Messaging.TenantIntegrationEvents;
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
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Serilog;
using StackExchange.Redis;
using TaxVision.Catalog.Application;
using TaxVision.Catalog.Infrastructure;
using TaxVision.Catalog.Infrastructure.Persistence;
using Wolverine;
using Wolverine.EntityFrameworkCore;
using Wolverine.ErrorHandling;
using Wolverine.RabbitMQ;
using Wolverine.SqlServer;

var builder = WebApplication.CreateBuilder(args);

builder.Host.UseTaxVisionSerilog("catalog-service");

builder
    .Services.AddControllers()
    .AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()))
    .AddActorTypeAuthorization();
builder.Services.AddOpenApi();
builder.Services.AddSwaggerGen();

builder.Services.AddBuildingBlocks();
builder.Services.AddTimeZoneSelfCheck();
builder.Services.AddCatalogInfrastructure(builder.Configuration);
builder.Services.AddRedisCache(builder.Configuration);
builder.Services.AddSessionDenylist(builder.Configuration);
builder.Services.AddTaxVisionJwtAuthentication(builder.Configuration);

// RBAC — [HasPermission] catalog.* en los controllers. PermissionPolicyProvider construye la policy
// contra IUserPermissionsSource; AddUserPermissionsSource elige ProjectionPermissionsSource
// (Authorization:PermissionsSource="Projection"). Service token → claim "perm"; humano → proyección local.
builder.Services.AddSingleton<
    Microsoft.AspNetCore.Authorization.IAuthorizationPolicyProvider,
    PermissionPolicyProvider
>();
builder.Services.AddUserPermissionsSource(builder.Configuration, Assembly.GetExecutingAssembly());

// Rate limiting tiered — [RateLimit] por endpoint (cuota por tenant/usuario, políticas catalog.*).
// AddTieredRateLimiting auto-registra el contador Redis desde IConnectionMultiplexer, que hay que
// registrar explícito (AddRedisCache solo aporta IDistributedCache). La escala por plan (tier-aware,
// TenantPlanCodeProjection) llega en la Fase 2; hoy hace fail-open a la cuota base.
builder.Services.AddTaxVisionRedis(
    builder.Configuration.GetConnectionString("Redis")
        ?? throw new InvalidOperationException("ConnectionStrings:Redis is missing.")
);

// RateLimit Fase 2 — escala por plan. Flag OFF por default (fail-open a la cuota base sin escalar,
// vía Null*Reader del TryAdd de AddTieredRateLimiting) hasta que un entorno provisione las credenciales
// M2M (ServiceAuthClient) + la URL del catálogo de Subscription y lo encienda. Debe ir ANTES de
// AddTieredRateLimiting para ganar el registro sobre los defaults Null.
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
builder.Services.AddPlatformOps(builder.Configuration, "catalog");

builder.Services.AddTaxVisionOpenTelemetry(builder.Configuration, "catalog-service");

var rabbitUri = new Uri(
    builder.Configuration["RabbitMq:Uri"] ?? throw new InvalidOperationException("RabbitMq:Uri is missing.")
);

builder
    .Services.AddHealthChecks()
    .AddDbContextCheck<CatalogDbContext>("sql-server", tags: ["ready"])
    .AddCheck("rabbitmq", new TcpEndpointHealthCheck(rabbitUri.Host, rabbitUri.Port), tags: ["ready"]);

builder.Host.UseWolverine(options =>
{
    options.UseTaxVisionCodeGeneration(builder.Environment, builder.Configuration, typeof(Program).Assembly);
    options.Discovery.IncludeAssembly(typeof(AssemblyMarker).Assembly);

    // RBAC Fase 7 — consumers de proyección de permisos (clases estáticas): registro EXPLÍCITO por tipo,
    // la discovery convencional no siempre las levanta.
    options.Discovery.IncludeType(
        typeof(TaxVision.Catalog.Application.Permissions.Consumers.UserRolesChangedPermissionsProjectionConsumer)
    );
    options.Discovery.IncludeType(
        typeof(TaxVision.Catalog.Application.Permissions.Consumers.RolePermissionsChangedPermissionsProjectionConsumer)
    );

    // RateLimit Fase 2 — consumer estático que mantiene la proyección de plan-code al día desde
    // TenantEntitlementsChangedIntegrationEvent (Subscription). Registro explícito por tipo.
    options.Discovery.IncludeType(
        typeof(TaxVision.Catalog.Application.RateLimiting.Consumers.TenantPlanCodeProjectionConsumer)
    );

    options.ServiceLocationPolicy = ServiceLocationPolicy.AllowedButWarn;

    var sqlConn =
        builder.Configuration.GetConnectionString("Default")
        ?? throw new InvalidOperationException("Connection string 'Default' is missing.");

    options.UseTaxVisionRabbitMq(rabbitUri);
    options.PersistMessagesWithSqlServer(sqlConn);
    options.Policies.UseDurableOutboxOnAllSendingEndpoints();
    options.UseEntityFrameworkCoreTransactions().WithDbContextAbstraction<IUnitOfWork, CatalogDbContext>();
    options.Policies.AutoApplyTransactions();
    options.UseTaxVisionConflictPolicy();
    options.ApplyStandardFailurePolicies();

    // Eventos de resultado publicados. Sin esto, bus.PublishAsync los descarta en silencio.
    options.PublishMessage<CatalogItemCreatedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<CatalogItemDeactivatedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<CatalogItemTrackingChangedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<TenantPurgeStepCompletedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // Auditoría del operador al reintentar o descartar de la cola de errores: la consume Auth.
    options.PublishMessage<PlatformOperatorActionRecordedIntegrationEvent>().ToRabbitExchange("taxvision-events");

    // Sin consumidor hoy: en el fanout solo dejaban "No known handler". Este exchange no tiene colas ligadas.
    options.PublishMessage<CatalogItemUpdatedIntegrationEvent>().ToRabbitExchange("taxvision-catalog-items");
    options.PublishMessage<CatalogItemPriceChangedIntegrationEvent>().ToRabbitExchange("taxvision-catalog-items");

    options
        .Policies.ForMessagesOfType<IIntegrationEvent>()
        .AddMiddleware(typeof(BuildingBlocks.Web.Tenancy.IntegrationEventTenantMiddleware));
    options.Policies.AddMiddleware(typeof(BuildingBlocks.Web.Tenancy.LocalCommandTenantMiddleware));

    options
        .ListenToRabbitQueue("catalog-events", queue => queue.BindExchange("taxvision-events", string.Empty))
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
    app.UseSwaggerUI(c => c.SwaggerEndpoint("/openapi/v1.json", "Catalog API v1"));
}

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseSerilogRequestLogging();
app.UseMiddleware<ExceptionHandlingMiddleware>();

if (!app.Environment.IsDevelopment())
    app.UseHttpsRedirection();

app.UseAuthentication();
app.UseMiddleware<BuildingBlocks.Web.Tenancy.JwtTenantContextMiddleware>();
app.UseMiddleware<BuildingBlocks.Web.Session.SessionDenylistMiddleware>();

// PC-15: los 403 a un operador quedan como "Denied" en la auditoría de plataforma.
app.UsePlatformOperatorDenialAudit("Catalog");
app.UseAuthorization();

app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") });

app.MapControllers();
app.MapPlatformOps();

app.Run();

public partial class Program;
