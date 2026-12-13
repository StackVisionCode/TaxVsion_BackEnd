using System.Reflection;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using BuildingBlocks.Infrastructure.Caching;
using BuildingBlocks.Infrastructure.Redis;
using BuildingBlocks.Messaging;
using BuildingBlocks.Messaging.CalendarIntegrationEvents;
using BuildingBlocks.Messaging.ReminderIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.BotProtection;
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
using StackExchange.Redis;
using TaxVision.Calendar.Api.Controllers;
using TaxVision.Calendar.Application;
using TaxVision.Calendar.Application.Backfill;
using TaxVision.Calendar.Infrastructure;
using TaxVision.Calendar.Infrastructure.Observability;
using TaxVision.Calendar.Infrastructure.Persistence;
using Wolverine;
using Wolverine.EntityFrameworkCore;
using Wolverine.ErrorHandling;
using Wolverine.RabbitMQ;
using Wolverine.SqlServer;

var builder = WebApplication.CreateBuilder(args);

// ---------- Logging ----------
builder.Host.UseTaxVisionSerilog("calendar-service");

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
builder.Services.AddCalendarInfrastructure(builder.Configuration);
builder.Services.AddRedisCache(builder.Configuration);
builder.Services.AddSessionDenylist(builder.Configuration);
builder.Services.AddTaxVisionJwtAuthentication(builder.Configuration);

// El Meter propio va como meter adicional: sin esto los contadores suben en memoria y el dashboard
// queda vacío sin un solo error.
builder.Services.AddTaxVisionOpenTelemetry(builder.Configuration, "calendar-service", CalendarMetrics.MeterName);

// Autorizacion por permiso: [HasPermission("calendar.read")]. Los admins pasan siempre.
builder.Services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();

// Gate de módulo: exige que el plan del tenant habilite el módulo del permiso. El escalón se decide
// POR MÓDULO en `Authorization:ModuleGate` (ver ModuleGateSettings); un módulo fuera del escalón
// sigue en log-only. El registro valida la lista al arrancar. El lector de la proyección local
// (ITenantEntitlementModulesReader) lo registra la Infrastructure.
BuildingBlocks.Web.ActorTypeAuthorization.ModuleGateRegistration.AddModuleGate(builder.Services, builder.Configuration);

// CP-08 (D-45): el token de solo exportación (oficina cerrada) y la marca de oficina bloqueada solo abren las
// acciones de exportación; ahí se salta el gate de módulo.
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
// (fail-open). Los lectores reales son Scoped porque leen el DbContext y el HttpClient por request,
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
builder.Services.AddPlatformOps(builder.Configuration, "calendar");

// La respuesta pública del correo (RSVP) no tiene tenant ni usuario: cupo nativo por IP y ruta.
builder.Services.AddRateLimiter(options =>
{
    options.UseTaxVisionRejectionResponse();
    options.AddPolicy(
        CalendarRsvpController.RateLimitPolicy,
        context =>
            TaxVisionRateLimitPartition.GetFixedWindowLimiter(
                $"{context.Connection.RemoteIpAddress?.ToString() ?? "unknown"}:{context.Request.Path.Value?.ToLowerInvariant()}",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 10,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                    AutoReplenishment = true,
                }
            )
    );

    // La demo pública del landing: mismo criterio, un cupo por IP y ruta para cada tipo de paso.
    AddPublicBookingPolicy(options, PublicBookingController.ReadPolicy, 60);
    AddPublicBookingPolicy(options, PublicBookingController.BookingPolicy, 5);
    AddPublicBookingPolicy(options, PublicBookingController.VerifyPolicy, 10);
    AddPublicBookingPolicy(options, PublicBookingController.ManagePolicy, 10);
});

// Anti-bot del formulario de la demo. Sin claves, la página responde que no hay reservas (fail-closed).
builder.Services.AddTurnstileVerification(builder.Configuration.GetSection("Calendar:PublicBooking:Turnstile"));
builder.Services.AddScoped<
    TaxVision.Calendar.Application.PublicBookings.Abstractions.IPublicBookingBotCheck,
    TaxVision.Calendar.Api.PublicBookings.TurnstilePublicBookingBotCheck
>();

// ---------- Health checks ----------
var rabbitUri = new Uri(
    builder.Configuration["RabbitMq:Uri"] ?? throw new InvalidOperationException("RabbitMq:Uri is missing.")
);

builder
    .Services.AddHealthChecks()
    .AddDbContextCheck<CalendarDbContext>("sql-server", tags: ["ready"])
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

    options.UseTaxVisionRabbitMq(rabbitUri);
    options.PersistMessagesWithSqlServer(sqlConn);
    options.Policies.UseDurableOutboxOnAllSendingEndpoints();
    options.UseEntityFrameworkCoreTransactions().WithDbContextAbstraction<IUnitOfWork, CalendarDbContext>();
    options.Policies.AutoApplyTransactions();

    options.UseTaxVisionConflictPolicy();
    options.ApplyStandardFailurePolicies();

    // BB-1: los eventos de la cita salen con su transacción y sus handlers devuelven los avisos. En serie, para
    // que los avisos de una misma cita salgan en el orden del commit.
    options.UseTaxVisionDomainEvents();
    options.LocalQueue(DomainEventDispatchExtensions.DomainEventsQueue).Sequential();

    // BB-2: lo que entra a una cola local sobrevive a un reinicio.
    options.UseTaxVisionDurableLocalQueues();

    // CAL-5: en serie. El primero siembra y los repetidos de una ráfaga encuentran el estado hecho.
    options.LocalQueueFor<BackfillTenantCustomersCommand>().Sequential();

    // Restaura el TenantContext dentro del scope que Wolverine crea para cada handler.
    options
        .Policies.ForMessagesOfType<IIntegrationEvent>()
        .AddMiddleware(typeof(BuildingBlocks.Web.Tenancy.IntegrationEventTenantMiddleware));
    options.Policies.AddMiddleware(typeof(BuildingBlocks.Web.Tenancy.LocalCommandTenantMiddleware));

    // Un PublishMessage<T>() por cada PublishAsync. Falta uno y ese evento nunca sale del outbox.
    options.PublishMessage<AppointmentScheduledIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<AppointmentRescheduledIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<AppointmentCancelledIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<OccurrenceCancelledIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<CalendarSeriesSplitIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<AppointmentAttendeeAddedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<AppointmentAttendeeRespondedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<AppointmentStartingSoonIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<AppointmentMeetingRoomRequestedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // Faltaban: sin ruta Wolverine los descartaba y Notification nunca avisaba (IntegrationEventRoutingTests).
    options.PublishMessage<AppointmentDetailsChangedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<AppointmentBookingRequestedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<AppointmentBookingDeclinedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<PublicBookingCodeRequestedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<PublicBookingConfirmedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<PublicBookingRescheduledIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<PublicBookingCancelledIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<PublicBookingReminderDueIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<PublicBookingAlreadyBookedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<BookingPageHostChangedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<PublicBookingNeedsRescheduleIntegrationEvent>().ToRabbitExchange("taxvision-events");

    // Contratos de Reminder, no de Calendar: los define Reminder y Calendar solo los publica.
    options.PublishMessage<ReminderRequestedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<ReminderTargetMovedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<ReminderTargetClosedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // Auditoría de operadores: la consume Auth (PlatformAuditEntries).
    options
        .PublishMessage<BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformOperatorActionRecordedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");
    // V2-F5-L11: acuse de la purga de una oficina; lo consume Tenant.
    options
        .PublishMessage<BuildingBlocks.Messaging.TenantIntegrationEvents.TenantPurgeStepCompletedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");
    // PB-07: acuse del borrado de un cliente; lo consume Customer.
    options
        .PublishMessage<BuildingBlocks.Messaging.CustomerIntegrationEvents.CustomerErasureStepCompletedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");

    // Cola propia: por aca entran los eventos de Auth (RBAC), Subscription, Customer y Communication.
    options
        .ListenToRabbitQueue("calendar-events", queue => queue.BindExchange("taxvision-events", string.Empty))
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
    app.UseSwaggerUI(c => c.SwaggerEndpoint("/openapi/v1.json", "Calendar API v1"));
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
// [HasPermission] necesita el tenant poblado durante su propia evaluacion.
app.UseMiddleware<BuildingBlocks.Web.Tenancy.JwtTenantContextMiddleware>();

app.UseMiddleware<BuildingBlocks.Web.Session.SessionDenylistMiddleware>();

// PC-15: los 403 a un operador quedan como "Denied" en la auditoría de plataforma.
app.UsePlatformOperatorDenialAudit("Calendar");
app.UseAuthorization();
app.UseRateLimiter();

app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") });

app.MapControllers();
app.MapPlatformOps();

app.Run();

static void AddPublicBookingPolicy(RateLimiterOptions options, string policy, int permitsPerMinute) =>
    options.AddPolicy(
        policy,
        context =>
            TaxVisionRateLimitPartition.GetFixedWindowLimiter(
                $"{policy}:{context.Connection.RemoteIpAddress?.ToString() ?? "unknown"}:{context.Request.Path.Value?.ToLowerInvariant()}",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = permitsPerMinute,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                    AutoReplenishment = true,
                }
            )
    );

public partial class Program;
