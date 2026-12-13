using System.Reflection;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using BuildingBlocks.Infrastructure.Caching;
using BuildingBlocks.Infrastructure.RateLimiting;
using BuildingBlocks.Infrastructure.Redis;
using BuildingBlocks.Messaging;
using BuildingBlocks.Messaging.ClientFormsIntegrationEvents;
using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using BuildingBlocks.Messaging.ReminderIntegrationEvents;
using BuildingBlocks.Messaging.TasksIntegrationEvents;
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
using Microsoft.AspNetCore.Routing;
using Serilog;
using StackExchange.Redis;
using TaxVision.Tasks.Api.Authorization;
using TaxVision.Tasks.Api.Filters;
using TaxVision.Tasks.Application;
using TaxVision.Tasks.Infrastructure;
using TaxVision.Tasks.Infrastructure.Observability;
using TaxVision.Tasks.Infrastructure.Persistence;
using Wolverine;
using Wolverine.EntityFrameworkCore;
using Wolverine.ErrorHandling;
using Wolverine.RabbitMQ;
using Wolverine.SqlServer;

var builder = WebApplication.CreateBuilder(args);

// ---------- Logging ----------
builder.Host.UseTaxVisionSerilog("tasks-service");

// ---------- MVC + JSON ----------
builder
    .Services.AddControllers(options => options.Filters.Add<ClientFormsAccessFilter>())
    .AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()))
    .AddActorTypeAuthorization();

builder.Services.AddOpenApi();
builder.Services.AddSwaggerGen();
builder.Services.AddScoped<ClientFormsAccessFilter>();
builder.Services.AddScoped<FormSessionFilter>();
builder.Services.AddScoped<PublicFormSessionContext>();
builder.Services.AddScoped<FormPublisherCapabilitiesResolver>();

// ---------- BuildingBlocks + Infrastructure + Auth + OTEL ----------
builder.Services.AddBuildingBlocks();
builder.Services.AddTimeZoneSelfCheck();

// Auditoría de operadores de plataforma: la Api sella el comando solo si está encendida.
builder.Services.Configure<BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformAuditOptions>(
    builder.Configuration.GetSection(
        BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformAuditOptions.SectionName
    )
);
builder.Services.AddTasksInfrastructure(builder.Configuration);
builder.Services.AddRedisCache(builder.Configuration);
builder.Services.AddSessionDenylist(builder.Configuration);
builder.Services.AddTaxVisionJwtAuthentication(builder.Configuration);

// TaskMetrics y ClientFormsMetrics van como meters adicionales: AddTaxVisionOpenTelemetry solo registra
// AddMeter(serviceName), y un Meter propio no declarado acá no exporta nada — los contadores suben
// en memoria y el panel queda vacío sin ningún error.
builder.Services.AddTaxVisionOpenTelemetry(
    builder.Configuration,
    "tasks-service",
    TaskMetrics.MeterName,
    ClientFormsMetrics.MeterName
);

// Autorización por permiso: [HasPermission("tasks.read")]. Los admins pasan siempre.
builder.Services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();

// Gate de módulo: exige que el plan del tenant habilite el módulo del permiso. El escalón se decide
// POR MÓDULO en `Authorization:ModuleGate` (ver ModuleGateSettings); un módulo fuera del escalón
// sigue en log-only. El registro valida la lista al arrancar. El lector de la proyección local
// (ITenantEntitlementModulesReader) lo registra la Infrastructure.
BuildingBlocks.Web.ActorTypeAuthorization.ModuleGateRegistration.AddModuleGate(builder.Services, builder.Configuration);

// V2-F5-L12: el token de solo exportación de una oficina cerrada solo entra a las acciones de exportación.
BuildingBlocks.Web.ActorTypeAuthorization.ClosedTenantExportRegistration.AddClosedTenantExportAccess(builder.Services);

// Revienta al arrancar si hay endpoints con [HasPermission] y la config no pide "Projection".
builder.Services.AddUserPermissionsSource(builder.Configuration, Assembly.GetExecutingAssembly());

// ---------- Rate limiting ----------
// AddTieredRateLimiting necesita el multiplexer crudo; AddRedisCache solo aporta IDistributedCache.
builder.Services.AddTaxVisionRedis(
    builder.Configuration.GetConnectionString("Redis")
        ?? throw new InvalidOperationException("ConnectionStrings:Redis is missing.")
);

// Con EnforceTierQuotas apagado se cae a los Null*Reader y todo aplica la cuota base sin escalar
// (fail-open). Los lectores reales son Scoped* porque leen el DbContext y el HttpClient por request,
// mientras que el resolver que los consume es Singleton.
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
builder.Services.AddPlatformOps(builder.Configuration, "tasks");
builder.Services.AddRateLimiter(options =>
{
    options.UseTaxVisionRejectionResponse();
    AddPublicFormsPolicy(options, "public-forms", 20);
    AddPublicFormsPolicy(options, "public-forms-upload", 10);
    AddPublicFormsPolicy(options, "public-forms-challenge", 5);
});

// ---------- Health checks ----------
var rabbitUri = new Uri(
    builder.Configuration["RabbitMq:Uri"] ?? throw new InvalidOperationException("RabbitMq:Uri is missing.")
);

builder
    .Services.AddHealthChecks()
    .AddDbContextCheck<TasksDbContext>("sql-server", tags: ["ready"])
    .AddCheck("rabbitmq", new TcpEndpointHealthCheck(rabbitUri.Host, rabbitUri.Port), tags: ["ready"]);

builder.Host.UseWolverine(options =>
{
    options.UseTaxVisionCodeGeneration(builder.Environment, builder.Configuration, typeof(Program).Assembly);
    options.Discovery.IncludeAssembly(typeof(AssemblyMarker).Assembly);
    options.Discovery.IncludeAssembly(typeof(TaxVision.Tasks.ClientForms.Application.AssemblyMarker).Assembly);

    // P2 — consumer compartido (kit) que mantiene la proyección de asignaciones cliente↔staff desde el
    // snapshot CustomerAssignmentsChanged de Customer. Vive fuera del assembly del servicio → registro explícito.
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
    options.UseEntityFrameworkCoreTransactions().WithDbContextAbstraction<IUnitOfWork, TasksDbContext>();
    options.Policies.AutoApplyTransactions();

    options.UseTaxVisionConflictPolicy();
    options.ApplyStandardFailurePolicies();

    // Eventos de dominio de los agregados: se guardan con el commit del handler y sus handlers devuelven los
    // eventos de integración. En serie, para que los avisos de una misma tarea salgan en el orden del commit.
    options.UseTaxVisionDomainEvents();
    options.LocalQueue(DomainEventDispatchExtensions.DomainEventsQueue).Sequential();

    // Toda cola local durable: lo publicado a un handler propio sobrevive a un reinicio.
    options.UseTaxVisionDurableLocalQueues();

    // Restaura el TenantContext dentro del scope que Wolverine crea para cada handler.
    options
        .Policies.ForMessagesOfType<IIntegrationEvent>()
        .AddMiddleware(typeof(BuildingBlocks.Web.Tenancy.IntegrationEventTenantMiddleware));
    options.Policies.AddMiddleware(typeof(BuildingBlocks.Web.Tenancy.LocalCommandTenantMiddleware));

    // Un PublishMessage<T>() por cada PublishAsync. Falta uno y ese evento nunca sale del outbox.
    options.PublishMessage<TaskCreatedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<TaskAssignedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<TaskCompletedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<TaskReopenedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<TaskCancelledIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<TaskDueChangedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<TaskUnblockedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<TaskSeriesEndedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<TaskWaitingOnClientIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<TaskAttachmentAddedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<TaskAttachmentDetachedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<TaskAttachmentRejectedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<FileSourceDeclaredIntegrationEvent>().ToRabbitExchange("taxvision-events");

    // V2-F5-L11: acuse de la purga de una oficina; lo consume Tenant.
    options
        .PublishMessage<BuildingBlocks.Messaging.TenantIntegrationEvents.TenantPurgeStepCompletedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");
    // PB-07: acuse del borrado de un cliente; lo consume Customer.
    options
        .PublishMessage<BuildingBlocks.Messaging.CustomerIntegrationEvents.CustomerErasureStepCompletedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");
    // Auditoría de operadores: la consume Auth (PlatformAuditEntries).
    options
        .PublishMessage<BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformOperatorActionRecordedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");
    options.PublishMessage<TaskOverdueIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<ClientRequestCreatedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<ClientRequestFulfilledIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<ClientRequestDocumentRejectedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<FormRequestAssignedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<FormRequestSubmittedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<FormRequestReturnedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<FormRequestCompletedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<FormRequestCancelledIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<FormAttachmentRejectedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<FormActionFailedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<FormRequestReminderDueIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options
        .PublishMessage<FormAccessLinkDeliveryRequestedIntegrationEvent>()
        .ToRabbitQueue("notification-client-form-commands");
    options
        .PublishMessage<FormAccessCodeDeliveryRequestedIntegrationEvent>()
        .ToRabbitQueue("notification-client-form-commands");
    options
        .PublishMessage<FormParticipantNotificationRequestedIntegrationEvent>()
        .ToRabbitQueue("notification-client-form-commands");
    options
        .PublishMessage<ClientFormNotificationSettingsSyncRequestedIntegrationEvent>()
        .ToRabbitQueue("notification-client-form-commands");
    options
        .PublishMessage<CustomerCreationFromFormRequestedIntegrationEvent>()
        .ToRabbitQueue("customer-client-form-commands");
    // P-13 — aplicar al perfil: comando punto a punto a Customer (ProtectedPayload).
    options
        .PublishMessage<CustomerProfileUpdateFromFormRequestedIntegrationEvent>()
        .ToRabbitQueue("customer-client-form-commands");
    // P-11 — Submission Summary: comando punto a punto a Documents (snapshot cifrado).
    options
        .PublishMessage<FormSubmissionSummaryRequestedIntegrationEvent>()
        .ToRabbitQueue("documents-client-form-summary");
    // P-18 — firma: comandos punto a punto a Signature (solo FileId, hash y datos del firmante).
    options
        .PublishMessage<SignatureRequestFromFormRequestedIntegrationEvent>()
        .ToRabbitQueue("signature-client-form-commands");
    options
        .PublishMessage<SignatureRequestCancellationRequestedIntegrationEvent>()
        .ToRabbitQueue("signature-client-form-commands");

    // X-5 — retención: comando punto a punto a CloudStorage para borrar archivos de Client Forms.
    options.PublishMessage<FilesDeletionRequestedIntegrationEvent>().ToRabbitQueue("cloudstorage-file-deletions");

    // Local y durable: la reasignación HTTP de archivos se reintenta fuera de la transacción que vinculó.
    options
        .LocalQueueFor<TaxVision.Tasks.ClientForms.Application.Actions.ReassignParticipantFilesRequested>()
        .UseDurableInbox();

    // Contratos de Reminder, no de Task: los define Reminder y Task sólo los publica.
    options.PublishMessage<ReminderRequestedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<ReminderTargetMovedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<ReminderTargetClosedIntegrationEvent>().ToRabbitExchange("taxvision-events");

    // Cola propia: por acá entran los eventos de Auth (RBAC), Subscription (plan del tenant),
    // Customer y CloudStorage.
    options
        .ListenToRabbitQueue("tasks-events", queue => queue.BindExchange("taxvision-events", string.Empty))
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
    app.UseSwaggerUI(c => c.SwaggerEndpoint("/openapi/v1.json", "Tasks API v1"));
}

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseSerilogRequestLogging();
app.UseMiddleware<ExceptionHandlingMiddleware>();

if (!app.Environment.IsDevelopment())
{
    app.UseHttpsRedirection();
}

app.UseAuthentication();

// El tenant sale solo del claim tenant_id del JWT verificado. Va antes de UseAuthorization():
// [HasPermission] necesita el tenant poblado durante su propia evaluación.
app.UseMiddleware<BuildingBlocks.Web.Tenancy.JwtTenantContextMiddleware>();

app.UseMiddleware<BuildingBlocks.Web.Session.SessionDenylistMiddleware>();

// PC-15: los 403 a un operador quedan como "Denied" en la auditoría de plataforma.
app.UsePlatformOperatorDenialAudit("Tasks");
app.UseAuthorization();
app.UseRateLimiter();

app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") });

// Semáforo de rotación de clave (X-9): fuera de "ready" para que no tumbe el servicio.
app.MapHealthChecks(
    "/health/key-versions",
    new HealthCheckOptions { Predicate = check => check.Tags.Contains("key-rotation") }
);

app.MapControllers();
app.MapPlatformOps();

app.Run();

static void AddPublicFormsPolicy(RateLimiterOptions options, string name, int permitLimit)
{
    options.AddPolicy(
        name,
        context =>
        {
            var client = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            var routeKey =
                (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText
                ?? context.Request.Path.Value?.ToLowerInvariant()
                ?? string.Empty;
            return TaxVisionRateLimitPartition.GetFixedWindowLimiter(
                $"{client}:{routeKey}",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = permitLimit,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                    AutoReplenishment = true,
                }
            );
        }
    );
}

public partial class Program;
