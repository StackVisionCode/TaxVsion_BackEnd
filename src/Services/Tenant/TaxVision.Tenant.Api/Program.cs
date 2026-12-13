using System.Reflection;
using System.Text.Json.Serialization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Infrastructure.Caching;
using BuildingBlocks.Infrastructure.RateLimiting;
using BuildingBlocks.Infrastructure.Redis;
using BuildingBlocks.Messaging;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Messaging.TenantIntegrationEvents;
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
using TaxVision.Tenant.Api.Common;
using TaxVision.Tenant.Application.Tenants.Commands;
using TaxVision.Tenant.Infrastructure;
using TaxVision.Tenant.Infrastructure.Persistence;
using Wolverine;
using Wolverine.EntityFrameworkCore;
using Wolverine.ErrorHandling;
using Wolverine.RabbitMQ;
using Wolverine.SqlServer;

var builder = WebApplication.CreateBuilder(args);
builder.Host.UseTaxVisionSerilog("tenant-service");

// 1) Structured loggin with Serilog
// builder.Host.UseSerilog((context, logger) => logger
//     .ReadFrom.Configuration(context.Configuration)
//     .Enrich.FromLogContext()
//     .Enrich.WithProperty("service", "tenant-service")
//     .WriteTo.Console()
//     .WriteTo.File(
//         Path.Combine(AppContext.BaseDirectory, "Logs", "tenant-.log"),
//         rollingInterval: RollingInterval.Day,
//         retainedFileCountLimit: 30));
builder.Services.AddSwaggerGen();
builder
    .Services.AddControllers()
    .AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()))
    .AddActorTypeAuthorization();
builder.Services.AddOpenApi();

// 2) Services Shared plus Services's Infrastructure
builder.Services.AddBuildingBlocks();
builder.Services.AddTimeZoneSelfCheck();

//  Added Cache's Services
builder.Services.AddRedisCache(builder.Configuration);
builder.Services.AddSessionDenylist(builder.Configuration);
builder.Services.AddTenantInfrastructure(builder.Configuration);
builder.Services.AddTaxVisionJwtAuthentication(builder.Configuration);
builder.Services.AddTaxVisionOpenTelemetry(builder.Configuration, "tenant-service");

// Tenant ES la fuente de PlatformSettings: no usa el refresco (AddPlatformSettings), solo la config de
// arranque con la que siembra su fila la primera vez.
builder.Services.Configure<PlatformSettingsOptions>(
    builder.Configuration.GetSection(PlatformSettingsOptions.SectionName)
);
builder.Services.AddHostedService<PlatformSettingsSeeder>();

// Auditoría de operadores de plataforma: la Api sella el comando solo si está encendida.
builder.Services.Configure<PlatformAuditOptions>(builder.Configuration.GetSection(PlatformAuditOptions.SectionName));

// Autorización por permiso ([HasPermission(...)], ver TenantBrandsController) — mismo mecanismo
// que Postmaster/Signature/Notification/Customer. Coexiste con las policies nombradas de abajo:
// PermissionPolicyProvider solo intercepta el prefijo "perm:", el resto cae al provider default.
// BuildingBlocks.ActorTypeAuthorization — Fase 3 del plan de autorización por actor type,
// reemplaza a la copia local que tenía este servicio. TenantController.Create es un gap conocido
// y deliberadamente diferido: el ticket de registro firmado (ver EffectiveTenantRegistrationResolver)
// no lleva claim actor_type por diseño (es un "capability token" de un solo uso, no una identidad
// persistente — mismo patrón que Auth0 Tickets API / OAuth authorization code), así que hoy solo
// PlatformAdmin pasa el nuevo filtro; el flujo de self-registration vía ticket queda bloqueado hasta
// que se agregue un mecanismo de opt-out explícito para este tipo de token (decisión pendiente,
// post Fase 3).
builder.Services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();

// H-05 — fuente de permisos de la Capa 2. Revienta al arrancar si hay endpoints con
// [HasPermission] y la config no pide "Projection": el claim `perm` ya no se emite (Fase
// 7.5.10), así que en modo Jwt esos endpoints darían 403 siempre, en silencio.
builder.Services.AddUserPermissionsSource(builder.Configuration, Assembly.GetExecutingAssembly());

// Acepta el ticket firmado por Auth (ReserveSubdomainHandler, claim reg_slug) o un
// PlatformAdmin creando un tenant directamente — ver TenantController.Create.
builder
    .Services.AddAuthorizationBuilder()
    .AddPolicy(
        "TenantRegistration",
        policy =>
            policy.RequireAssertion(context =>
                // PlatformAdmin se reconoce por el claim actor_type (inmutable), no por el nombre
                // del rol: ahí también viajan los custom roles del tenant.
                context.User.HasClaim("purpose", "tenant-registration")
                || context.User.HasClaim("actor_type", "PlatformAdmin")
            )
    )
    // PayFlow (Fase 14) — M2M desde Auth para chequear disponibilidad de subdominio
    // (GET internal/tenants/subdomain-available) durante el registro post-pago.
    .AddPolicy("ServiceOnly", policy => policy.RequireClaim("actor_type", "Service"));

// Rate limiting por tenant/usuario (Fase 4.2 del plan) — reemplaza el AddRateLimiter nativo de
// ASP.NET Core que tenía este servicio (una sola policy, "tenant-logo-upload") por el mismo
// [RateLimit]/IRateCounter tiered que ya corre en Customer desde Fase 3. La policy
// "tenant-registration" (IP, 5/min sobre POST /tenants) sigue sin existir acá — Fase 0.5 la dejó
// solo en el Gateway (RateLimitingRegistration.cs), ver el [RateLimitExempt] de
// TenantController.Create.
builder.Services.AddTaxVisionRedis(
    builder.Configuration.GetConnectionString("Redis")
        ?? throw new InvalidOperationException("ConnectionStrings:Redis is missing.")
);
builder.Services.AddSingleton<IRateCounter, RedisRateCounter>();

// V2-F8-L02: corridas de los jobs en Redis y estado de la mensajería en internal/ops/messaging.
builder.Services.AddPlatformOps(builder.Configuration, "tenant");

// RateLimit Fase 2 — piloto Customer (Fase 6) extendido a Tenant. Flag OFF por default (fail-open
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

var tenantRabbitUri = new Uri(
    builder.Configuration["RabbitMq:Uri"] ?? throw new InvalidOperationException("RabbitMq:Uri is missing.")
);
var tenantRedis = HostPort.Parse(builder.Configuration.GetConnectionString("Redis") ?? "localhost:6379", 6379);
builder
    .Services.AddHealthChecks()
    .AddDbContextCheck<TenantDbContext>("sql-server", tags: ["ready"])
    .AddCheck("redis", new TcpEndpointHealthCheck(tenantRedis.Host, tenantRedis.Port), tags: ["ready"])
    .AddCheck("rabbitmq", new TcpEndpointHealthCheck(tenantRabbitUri.Host, tenantRabbitUri.Port), tags: ["ready"]);

// 3)
builder.Host.UseWolverine(options =>
{
    options.UseTaxVisionCodeGeneration(builder.Environment, builder.Configuration, typeof(Program).Assembly);
    options.Discovery.IncludeAssembly(typeof(CreateTenantHandler).Assembly);
    // Consumer compartido (vive fuera de .Application): asignaciones de Customer para el ABAC de Team.
    options.Discovery.IncludeType(typeof(BuildingBlocks.CustomerVisibility.CustomerAssignmentsProjectionConsumer));
    options.ServiceLocationPolicy = ServiceLocationPolicy.AllowedButWarn;

    var rabbitUri =
        builder.Configuration["RabbitMq:Uri"] ?? throw new InvalidOperationException("RabbitMq:Uri is missing.");

    var sqlConn =
        builder.Configuration.GetConnectionString("Default")
        ?? throw new InvalidOperationException("Connection string 'Default' is missing.");

    options.UseTaxVisionRabbitMq(rabbitUri);
    options.PersistMessagesWithSqlServer(sqlConn);
    options.Policies.UseDurableOutboxOnAllSendingEndpoints();
    options.UseEntityFrameworkCoreTransactions().WithDbContextAbstraction<IUnitOfWork, TenantDbContext>();
    options.Policies.AutoApplyTransactions();

    options.PublishMessage<TenantCreatedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<TenantStatusChangedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // Renombre / cambio de zona horaria (PUT tenants/current): estado completo para las proyecciones.
    options.PublishMessage<TenantUpdatedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<TenantTimeZoneChangedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // Perfil público de la oficina (PUT tenants/current/profile + importación desde Billing).
    options.PublishMessage<TenantProfileChangedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // SCR-PB: marca de correo hacia Scribe.
    options.PublishMessage<TenantEmailBrandingChangedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // Cumplimiento (F4): años de retención (PUT tenants/current/compliance) y aviso anual del WISP (job diario).
    options.PublishMessage<TenantRecordRetentionChangedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<OfficeWispReviewDueIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // Retención de oficinas cerradas (V2-F5-L09/L10): avisos al dueño y solicitud de purga a los servicios.
    options.PublishMessage<TenantPurgeNoticeDueIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<TenantPurgeRequestedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // CP-11: purga estancada; Notification avisa a los operadores.
    options.PublishMessage<TenantPurgeStalledIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // V2-F5-L11: acuse de Tenant como participante. Sin ruta local: vuelve una sola vez por tenant-events a
    // TenantPurgeStepCompletedConsumer, igual que el de los demás servicios.
    options.PublishMessage<TenantPurgeStepCompletedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // Retiro del responsable de seguridad (D-3): la designación queda vacante y se avisa a los admins.
    options.PublishMessage<OfficeSecurityCoordinatorVacatedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<SaveFileRequestedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<TenantLogoUpdatedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<TenantLogoRemovedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<PlatformSettingsChangedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // Auditoría de operadores: la consume Auth (PlatformAuditEntries).
    options.PublishMessage<PlatformOperatorActionRecordedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // PayFlow (Fase 16) — publicado por InternalTenantProvisioningController.
    options.PublishMessage<TenantCreatedForOnboardingIntegrationEvent>().ToRabbitExchange("taxvision-events");

    // Sin una cola de entrada bindeada al fanout "taxvision-events", Wolverine descubre el
    // handler en el assembly (Discovery.IncludeAssembly de arriba) pero no tiene de donde
    // recibir el mensaje — TenantBrandAssetScanResultConsumer nunca correría.
    options
        .ListenToRabbitQueue(
            "tenant-events",
            queue =>
            {
                queue.BindExchange("taxvision-events", string.Empty);
            }
        )
        .UseDurableInbox();

    options.UseTaxVisionConflictPolicy();
    options.ApplyStandardFailurePolicies();

    // TEN-6: la invalidación de la caché de marca sobrevive a un reinicio.
    options.UseTaxVisionDurableLocalQueues();

    // BB-1: eventos de dominio de Tenant; en serie para que los avisos salgan en el orden del commit.
    options.UseTaxVisionDomainEvents();
    options.LocalQueue(DomainEventDispatchExtensions.DomainEventsQueue).Sequential();
});
builder.Services.AddTaxVisionClientIpForwarding(builder.Configuration);

var app = builder.Build();

// IP real del cliente detras de Cloudflare/Caddy/Gateway (compartido) — primer middleware.
app.UseTaxVisionClientIp();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.UseSwagger();
    app.UseSwaggerUI(a =>
    {
        a.SwaggerEndpoint("/openapi/v1.json", "API v1");
    });
}

//4) Middleware's Pipe Line (the order of this, it's important)
app.UseMiddleware<CorrelationIdMiddleware>();
app.UseSerilogRequestLogging();
app.UseMiddleware<ExceptionHandlingMiddleware>();

if (!app.Environment.IsDevelopment())
{
    app.UseHttpsRedirection();
}

app.UseAuthentication();

// Tenant no tiene entidades ITenantOwned (ES el registro de tenants), así que hoy nada consume
// el TenantContext que llena este middleware. Se mantiene por consistencia con los demás
// servicios y para que el orden ya sea correcto si aparece un consumer de Projection.
app.UseMiddleware<BuildingBlocks.Web.Tenancy.JwtTenantContextMiddleware>();

app.UseMiddleware<BuildingBlocks.Web.Session.SessionDenylistMiddleware>();

// PC-15: los 403 a un operador quedan como "Denied" en la auditoría de plataforma.
app.UsePlatformOperatorDenialAudit("Tenant");
app.UseAuthorization();
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") });
app.MapControllers();
app.MapPlatformOps();
app.Run();

public partial class Program;
