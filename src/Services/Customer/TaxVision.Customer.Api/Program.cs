using System.Reflection;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using BuildingBlocks.Infrastructure.Caching;
using BuildingBlocks.Infrastructure.RateLimiting;
using BuildingBlocks.Infrastructure.Redis;
using BuildingBlocks.Messaging;
using BuildingBlocks.Messaging.ClientFormsIntegrationEvents;
using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using BuildingBlocks.Messaging.CustomerIntegrationEvents;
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
using TaxVision.Customer.Application.Customers.Commands.Create;
using TaxVision.Customer.Infrastructure;
using TaxVision.Customer.Infrastructure.Persistence;
using Wolverine;
using Wolverine.EntityFrameworkCore;
using Wolverine.ErrorHandling;
using Wolverine.RabbitMQ;
using Wolverine.SqlServer;

var builder = WebApplication.CreateBuilder(args);

// ---------- Logging ----------
builder.Host.UseTaxVisionSerilog("customer-service");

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

// Auditoría de operadores de plataforma: la Api sella la consulta solo si está encendida.
builder.Services.Configure<BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformAuditOptions>(
    builder.Configuration.GetSection(
        BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformAuditOptions.SectionName
    )
);
builder.Services.AddCustomerInfrastructure(builder.Configuration);

// SR-03: el bearer de la petición viaja a Auth en los M2M de credenciales del portal.
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<
    TaxVision.Customer.Application.Abstractions.IActorAccessTokenReader,
    TaxVision.Customer.Api.Security.HttpActorAccessTokenReader
>();

// Flag de visibilidad por asignación (default false = todos ven todo hasta el backfill).
builder
    .Services.AddOptions<TaxVision.Customer.Application.Abstractions.CustomerVisibilityOptions>()
    .Bind(
        builder.Configuration.GetSection(
            TaxVision.Customer.Application.Abstractions.CustomerVisibilityOptions.SectionName
        )
    );
builder.Services.AddRedisCache(builder.Configuration);
builder.Services.AddSessionDenylist(builder.Configuration);
builder.Services.AddTaxVisionJwtAuthentication(builder.Configuration);

// CustomerFiscalMetrics va como meter adicional: AddTaxVisionOpenTelemetry solo registra AddMeter(serviceName),
// y un Meter propio no declarado acá no exporta nada (los gauges suben en memoria y el panel queda vacío).
builder.Services.AddTaxVisionOpenTelemetry(
    builder.Configuration,
    "customer-service",
    TaxVision.Customer.Infrastructure.Observability.CustomerFiscalMetrics.MeterName
);

// Autorización por permiso ([HasPermission("customers.*")]); los admins pasan siempre.
// BuildingBlocks.ActorTypeAuthorization — Fase 3 del plan de autorización por actor type,
// reemplaza a la copia local que tenía este servicio.
builder.Services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();

// Gate de módulo: exige que el plan del tenant habilite el módulo del permiso. El escalón se decide
// POR MÓDULO en `Authorization:ModuleGate` (ver ModuleGateSettings); un módulo fuera del escalón
// sigue en log-only. El registro valida la lista al arrancar. El lector de la proyección local
// (ITenantEntitlementModulesReader) lo registra la Infrastructure.
BuildingBlocks.Web.ActorTypeAuthorization.ModuleGateRegistration.AddModuleGate(builder.Services, builder.Configuration);

// V2-F5-L12: el token de solo exportación de una oficina cerrada solo entra a las acciones de exportación.
BuildingBlocks.Web.ActorTypeAuthorization.ClosedTenantExportRegistration.AddClosedTenantExportAccess(builder.Services);

// H-05 — fuente de permisos de la Capa 2. Revienta al arrancar si hay endpoints con
// [HasPermission] y la config no pide "Projection": el claim `perm` ya no se emite (Fase
// 7.5.10), así que en modo Jwt esos endpoints darían 403 siempre, en silencio.
builder.Services.AddUserPermissionsSource(builder.Configuration, Assembly.GetExecutingAssembly());

// M2M interno (Correspondence Fase 2) — solo otros microservicios backend, nunca un usuario
// humano. Mismo patrón que Postmaster/Connectors/Subscription (claim actor_type=Service emitido
// por Auth vía client_credentials). Ver InternalCustomersController.
builder
    .Services.AddAuthorizationBuilder()
    .AddPolicy("ServiceOnly", policy => policy.RequireClaim("actor_type", "Service"));

// Rate limiting por tenant/usuario (Plan_Implementacion_Fases.md Fase 3) — reemplaza el
// FixedWindowRateLimiter local de "fiscal-reveal" (ver CustomerController.RevealTaxIdentifier,
// ahora con [RateLimit("customer.n.fiscal_reveal")]) y agrega piloto para Create/GetById.
// Requiere IRateCounter (F26) registrado por este mismo servicio — la conexión Redis a usar es
// decisión de cada microservicio.
builder.Services.AddTaxVisionRedis(
    builder.Configuration.GetConnectionString("Redis")
        ?? throw new InvalidOperationException("ConnectionStrings:Redis is missing.")
);
builder.Services.AddSingleton<IRateCounter, RedisRateCounter>();

// RateLimit Fase 6 (piloto Customer) — piloto de cuotas dinámicas por tier, mismo criterio de
// piloto-primero de Fase 3. Flag OFF por default (fail-open a la cuota base sin escalar, vía
// NullTenantPlanCodeReader/NullPlanRateLimitReader de AddTieredRateLimiting) hasta confirmar
// el comportamiento en real con el catálogo de Subscription.
if (builder.Configuration.GetValue<bool>("RateLimit:EnforceTierQuotas"))
{
    builder.Services.AddSingleton<BuildingBlocks.RateLimiting.ITenantPlanCodeReader, ScopedTenantPlanCodeReader>();
    builder.Services.AddSingleton<BuildingBlocks.RateLimiting.IPlanRateLimitReader, ScopedPlanRateLimitReader>();
}
builder.Services.AddTieredRateLimiting();

// CP-08: descarga anónima del ZIP cifrado del directorio, 6/min por IP (el token no abre bucket nuevo).
builder.Services.AddRateLimiter(options =>
{
    options.UseTaxVisionRejectionResponse();
    options.AddPolicy(
        TaxVision.Customer.Api.Controllers.FullTaxIdExportDownloadController.RateLimitPolicy,
        context =>
            TaxVisionRateLimitPartition.GetFixedWindowLimiter(
                partitionKey: $"{context.Connection.RemoteIpAddress?.ToString() ?? "unknown"}:full-tax-id-export",
                factory: _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 6,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                    AutoReplenishment = true,
                }
            )
    );
});

// V2-F8-L02: corridas de los jobs en Redis y estado de la mensajería en internal/ops/messaging.
builder.Services.AddPlatformOps(builder.Configuration, "customer");

// ---------- Health checks ----------
var rabbitUri = new Uri(
    builder.Configuration["RabbitMq:Uri"] ?? throw new InvalidOperationException("RabbitMq:Uri is missing.")
);

builder
    .Services.AddHealthChecks()
    .AddDbContextCheck<CustomerDbContext>("sql-server", tags: ["ready"])
    .AddCheck("rabbitmq", new TcpEndpointHealthCheck(rabbitUri.Host, rabbitUri.Port), tags: ["ready"])
    // B-9/X-9 — semáforo de rotación de clave fiscal; fuera de "ready" (ver /health/key-versions más abajo).
    .AddCheck<TaxVision.Customer.Infrastructure.Security.CustomerFiscalKeyVersionsHealthCheck>(
        "customer-fiscal-key-versions",
        tags: ["key-rotation"]
    );

builder.Host.UseWolverine(options =>
{
    options.UseTaxVisionCodeGeneration(builder.Environment, builder.Configuration, typeof(Program).Assembly);
    options.Discovery.IncludeAssembly(typeof(CreateCustomerHandler).Assembly);
    // Zona de cada oficina: consumer compartido de TenantTimeZones, vive fuera de Application.
    options.Discovery.IncludeType(typeof(BuildingBlocks.TenantTimeZones.TenantTimeZoneProjectionConsumer));
    options.ServiceLocationPolicy = ServiceLocationPolicy.AllowedButWarn;

    var sqlConn =
        builder.Configuration.GetConnectionString("Default")
        ?? throw new InvalidOperationException("Connection string 'Default' is missing.");

    options.UseTaxVisionRabbitMq(rabbitUri);
    options.PersistMessagesWithSqlServer(sqlConn);
    options.Policies.UseDurableOutboxOnAllSendingEndpoints();
    options.UseEntityFrameworkCoreTransactions().WithDbContextAbstraction<IUnitOfWork, CustomerDbContext>();
    options.Policies.AutoApplyTransactions();

    // RBAC Fase 5 — restaura BuildingBlocks.Web.Tenancy.TenantContext dentro del scope que Wolverine
    // crea para cada handler (bus.InvokeAsync local o consumer de integration event).
    options
        .Policies.ForMessagesOfType<BuildingBlocks.Messaging.IIntegrationEvent>()
        .AddMiddleware(typeof(BuildingBlocks.Web.Tenancy.IntegrationEventTenantMiddleware));
    options.Policies.AddMiddleware(typeof(BuildingBlocks.Web.Tenancy.LocalCommandTenantMiddleware));

    options.UseTaxVisionConflictPolicy();
    options.ApplyStandardFailurePolicies();

    // Eventos de dominio del cliente: se guardan con el commit del handler y sus handlers devuelven los eventos
    // de integración. En serie, para que los avisos de un mismo cliente salgan en el orden del commit.
    options.UseTaxVisionDomainEvents();
    options.LocalQueue(DomainEventDispatchExtensions.DomainEventsQueue).Sequential();

    // Toda cola local durable: lo publicado a un handler propio (p. ej. RunCustomerImportMessage) sobrevive a un reinicio.
    options.UseTaxVisionDurableLocalQueues();

    // Consume File* de CloudStorage (resultado del escaneo del archivo de import subido
    // directo a MinIO, ver ImportFileScanResultConsumer — Fase D para Customer) y FileSaveRejected
    // (imports y fotos de cliente que CloudStorage no llegó a registrar).
    options
        .ListenToRabbitQueue(
            "customer-events",
            queue =>
            {
                queue.BindExchange("taxvision-events", string.Empty);
            }
        )
        .UseDurableInbox();

    // Comandos de formularios de cliente: punto a punto, nunca enlazada al fanout.
    options.ListenToRabbitQueue("customer-client-form-commands").UseDurableInbox();

    options.PublishMessage<CustomerArchivedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // PB-07: "Delete client"; cada servicio anonimiza lo suyo y acusa.
    options.PublishMessage<CustomerErasureRequestedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<CustomerUpdatedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<CustomerCreatedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<CustomersBulkImportedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<CustomersImportChunkCommittedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<CustomerImportFailedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<CustomerReactivatedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<CustomerActivatedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<CustomerDeactivatedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<CustomerPreparerAssignedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<CustomerPreparerUnassignedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<CustomerAssignmentsChangedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<CustomerCreationFromFormCompletedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<CustomerCreationFromFormRejectedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // P-13 — hechos de "apply to profile" (Customer → Tasks).
    options
        .PublishMessage<CustomerProfileUpdateFromFormAppliedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");
    options
        .PublishMessage<CustomerProfileUpdateFromFormRejectedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");
    // Fase D — reemplaza la tabla CustomerImportFiles: el import sube directo a MinIO y
    // publica esto para que CloudStorage lo registre/escanee de forma asincrona.
    options.PublishMessage<SaveFileRequestedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // Foto de cliente reemplazada/quitada/archivada: borrado punto a punto (cola que escucha CloudStorage).
    options.PublishMessage<FilesDeletionRequestedIntegrationEvent>().ToRabbitQueue("cloudstorage-file-deletions");

    // Auditoría de operadores: la consume Auth (PlatformAuditEntries).
    options
        .PublishMessage<BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformOperatorActionRecordedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");
    // V2-F5-L11: acuse de la purga de una oficina, para la saga de Tenant.
    options
        .PublishMessage<BuildingBlocks.Messaging.TenantIntegrationEvents.TenantPurgeStepCompletedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");
});

builder.Services.AddTaxVisionClientIpForwarding(builder.Configuration);

var app = builder.Build();

// IP real del cliente detras de Cloudflare/Caddy/Gateway (compartido) — primer middleware.
app.UseTaxVisionClientIp();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.UseSwagger();
    app.UseSwaggerUI(c => c.SwaggerEndpoint("/openapi/v1.json", "Customer API v1"));
}

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseSerilogRequestLogging();
app.UseMiddleware<ExceptionHandlingMiddleware>();

if (!app.Environment.IsDevelopment())
{
    app.UseHttpsRedirection();
}

app.UseAuthentication();

// Setea BuildingBlocks.Web.Tenancy.TenantContext desde el JWT para el HasQueryFilter global de
// CustomerDbContext. Va ANTES de UseAuthorization() — en modo Projection, [HasPermission]
// necesita el tenant ya poblado durante su propia evaluación, que corre dentro de
// UseAuthorization().
app.UseMiddleware<BuildingBlocks.Web.Tenancy.JwtTenantContextMiddleware>();

app.UseMiddleware<BuildingBlocks.Web.Session.SessionDenylistMiddleware>();

// PC-15: los 403 a un operador quedan como "Denied" en la auditoría de plataforma.
app.UsePlatformOperatorDenialAudit("Customer");
app.UseAuthorization();
app.UseRateLimiter();

app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") });

// Semáforo de rotación de clave fiscal (B-9/X-9): fuera de "ready" para que no tumbe el servicio.
app.MapHealthChecks(
    "/health/key-versions",
    new HealthCheckOptions { Predicate = check => check.Tags.Contains("key-rotation") }
);

app.MapControllers();
app.MapPlatformOps();

app.Run();

// Requerido para que WebApplicationFactory<Program> (tests de integración, Fase 3 del plan de
// rate limiting) pueda referenciar este entry point desde TaxVision.Customer.Tests — Program.cs
// usa top-level statements, que generan una clase Program interna al assembly por default.
public partial class Program;
