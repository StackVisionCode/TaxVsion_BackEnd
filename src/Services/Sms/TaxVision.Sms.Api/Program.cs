using System.Reflection;
using System.Text.Json.Serialization;
using BuildingBlocks.Infrastructure.Caching;
using BuildingBlocks.Infrastructure.Redis;
using BuildingBlocks.Messaging;
using BuildingBlocks.Messaging.SmsIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform;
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
using TaxVision.Sms.Api.RateLimiting;
using TaxVision.Sms.Application;
using TaxVision.Sms.Infrastructure;
using TaxVision.Sms.Infrastructure.Messaging;
using TaxVision.Sms.Infrastructure.Persistence;
using TaxVision.Sms.Infrastructure.Providers.Platform;
using Wolverine;
using Wolverine.EntityFrameworkCore;
using Wolverine.ErrorHandling;
using Wolverine.RabbitMQ;
using Wolverine.SqlServer;

var builder = WebApplication.CreateBuilder(args);

builder.Host.UseTaxVisionSerilog("sms-service");

builder
    .Services.AddControllers()
    .AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()))
    .AddActorTypeAuthorization();
builder.Services.AddOpenApi();
builder.Services.AddSwaggerGen();

// CP-08 (D-45): segunda barrera del token de solo exportación. Sms no tiene gate de módulo: solo el filtro.
builder.Services.Configure<Microsoft.AspNetCore.Mvc.MvcOptions>(options =>
    options.Filters.Add(new BuildingBlocks.Web.ActorTypeAuthorization.ClosedTenantExportFilter())
);

builder.Services.AddBuildingBlocks();
builder.Services.AddTimeZoneSelfCheck();
builder.Services.AddSmsInfrastructure(builder.Configuration);

// Host público de la API (Tenant): base de los avisos de estado del proveedor. En desarrollo no se manda: el proveedor
// no llega a localhost. Va junto a ListenForPlatformSettings() en Wolverine.
builder.Services.AddPlatformSettings(builder.Configuration);
builder.Services.AddSingleton(sp => new SmsWebhookBaseUrl(() =>
    builder.Environment.IsDevelopment() ? null : $"https://{sp.GetRequiredService<IPlatformSettings>().Current.ApiHost}"
));
builder.Services.AddRedisCache(builder.Configuration);
builder.Services.AddSessionDenylist(builder.Configuration);
builder.Services.AddTaxVisionJwtAuthentication(builder.Configuration);

// RBAC — [HasPermission] en MessagesController. PermissionPolicyProvider construye la policy
// "perm:sms.send" contra IUserPermissionsSource; AddUserPermissionsSource elige ProjectionPermissionsSource
// (Authorization:PermissionsSource="Projection") — un token M2M satisface el permiso vía su claim "perm"
// (bypass de actor Service), un usuario humano vía la proyección local mantenida por los eventos de Auth.
builder.Services.AddSingleton<
    Microsoft.AspNetCore.Authorization.IAuthorizationPolicyProvider,
    PermissionPolicyProvider
>();
builder.Services.AddUserPermissionsSource(builder.Configuration, Assembly.GetExecutingAssembly());

// Rate limiting tiered — [RateLimit("sms.h.send")] en MessagesController (cuota por tenant/usuario).
// AddTieredRateLimiting auto-registra el contador Redis desde IConnectionMultiplexer, que hay que
// registrar explícito (AddRedisCache solo aporta IDistributedCache). La escala por plan (tier-aware,
// TenantPlanCodeProjection) llega en la Fase 2; hoy hace fail-open a la cuota base. Los webhooks
// (WebhooksController) son anónimos: los limita el limiter nativo por IP de abajo (SMS-07).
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
builder.Services.AddPlatformOps(builder.Configuration, "sms");

var webhookRateLimit =
    builder.Configuration.GetSection(SmsWebhookRateLimitOptions.SectionName).Get<SmsWebhookRateLimitOptions>()
    ?? new SmsWebhookRateLimitOptions();
builder.Services.AddRateLimiter(options =>
{
    options.UseTaxVisionRejectionResponse();
    options.AddPolicy(
        SmsWebhookRateLimiting.PolicyName,
        context => SmsWebhookRateLimiting.Partition(context, webhookRateLimit)
    );
});

builder.Services.AddTaxVisionOpenTelemetry(builder.Configuration, "sms-service");

var rabbitUri = new Uri(
    builder.Configuration["RabbitMq:Uri"] ?? throw new InvalidOperationException("RabbitMq:Uri is missing.")
);

builder
    .Services.AddHealthChecks()
    .AddDbContextCheck<SmsDbContext>("sql-server", tags: ["ready"])
    .AddCheck("rabbitmq", new TcpEndpointHealthCheck(rabbitUri.Host, rabbitUri.Port), tags: ["ready"]);

builder.Host.UseWolverine(options =>
{
    options.UseTaxVisionCodeGeneration(builder.Environment, builder.Configuration, typeof(Program).Assembly);
    options.Discovery.IncludeAssembly(typeof(AssemblyMarker).Assembly);

    // RBAC Fase 7 — los consumers de proyección de permisos son `static class` con `Handle`
    // estático. La discovery convencional por assembly NO siempre los levanta (bug real visto en
    // PaymentApp: "No known handler for UserRolesChangedIntegrationEvent" pese a ser byte-idéntico
    // al de otro servicio que sí funcionaba). Registro explícito por tipo — IncludeType(typeof(...)),
    // no el genérico IncludeType<T>() que no compila para clases estáticas (CS0718).
    options.Discovery.IncludeType(
        typeof(TaxVision.Sms.Application.Permissions.Consumers.UserRolesChangedPermissionsProjectionConsumer)
    );
    options.Discovery.IncludeType(
        typeof(TaxVision.Sms.Application.Permissions.Consumers.RolePermissionsChangedPermissionsProjectionConsumer)
    );

    // RateLimit Fase 2 — consumer que mantiene la proyección de plan-code al día desde Subscription.
    options.Discovery.IncludeType(
        typeof(TaxVision.Sms.Application.RateLimiting.Consumers.TenantPlanCodeProjectionConsumer)
    );

    // Punto de entrada genérico de envío de SMS (OTP de firma, invitación, entrega…): consume
    // SmsSendRequestedIntegrationEvent y lo ejecuta con SendSmsBatchCommand. Registro explícito por el
    // mismo motivo que los de arriba (static class + Handle estático).
    options.Discovery.IncludeType(typeof(TaxVision.Sms.Application.Messages.Consumers.SmsSendRequestedConsumer));

    // P2 — consumer compartido (kit) que mantiene la proyección de asignaciones cliente↔staff desde el
    // snapshot CustomerAssignmentsChanged de Customer. Registro explícito por el mismo motivo (static class).
    options.Discovery.IncludeType(typeof(BuildingBlocks.CustomerVisibility.CustomerAssignmentsProjectionConsumer));

    // SMS-16 — política de contacto del cliente desde CustomerCreated/Updated (mismo motivo: static class).
    options.Discovery.IncludeType(typeof(TaxVision.Sms.Application.Customers.Consumers.CustomerContactPolicyConsumer));

    // V2-F5-L11: purga de la oficina cerrada y su acuse.
    options.Discovery.IncludeType(typeof(TaxVision.Sms.Application.Purge.SmsTenantPurgeConsumer));

    // Tras guardar un proveedor o el orden, esta réplica vuelve a leerlos.
    options.Discovery.IncludeType(
        typeof(TaxVision.Sms.Application.Platform.Providers.SmsProviderSettingsChangedHandler)
    );
    options.ListenForPlatformSettings();

    options.ServiceLocationPolicy = ServiceLocationPolicy.AllowedButWarn;

    var sqlConn =
        builder.Configuration.GetConnectionString("Default")
        ?? throw new InvalidOperationException("Connection string 'Default' is missing.");

    var rabbit = options.UseTaxVisionRabbitMq(rabbitUri);
    options.PersistMessagesWithSqlServer(sqlConn);
    options.Policies.UseDurableOutboxOnAllSendingEndpoints();
    options.UseEntityFrameworkCoreTransactions().WithDbContextAbstraction<IUnitOfWork, SmsDbContext>();
    options.Policies.AutoApplyTransactions();
    options.UseTaxVisionConflictPolicy();
    options.ApplyStandardFailurePolicies();

    // La liquidación de un SMS que ya salió espera al Wallet con reintentos largos, en una cola durable (BB-2).
    options.Policies.Add(
        new WalletSettleRetryPolicy(
            builder.Configuration.GetSection(WalletSettleRetryOptions.SectionName).Get<WalletSettleRetryOptions>()
                ?? new WalletSettleRetryOptions()
        )
    );
    options.UseTaxVisionDomainEvents();
    options.UseTaxVisionDurableLocalQueues();

    // Eventos de resultado publicados (agnósticos). Sin esto, bus.PublishAsync los descarta en silencio.
    options.PublishMessage<SmsMessageAcceptedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<SmsMessageDeliveredIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<SmsMessageFailedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<SmsMessageSuppressedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<SmsMessageSentIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options
        .PublishMessage<BuildingBlocks.Messaging.TenantIntegrationEvents.TenantPurgeStepCompletedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");
    // PB-07: acuse del borrado de un cliente (lo consume Customer).
    options
        .PublishMessage<BuildingBlocks.Messaging.CustomerIntegrationEvents.CustomerErasureStepCompletedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");
    // Auditoría del operador al reintentar o descartar de la cola de errores: la consume Auth.
    options
        .PublishMessage<BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformOperatorActionRecordedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");
    // PB3: el resultado de una unidad de campaña vuelve a Campaigns por su exchange, fuera del fanout. La cola de
    // Campaigns se declara también aquí: un resultado publicado antes de que arranque Campaigns espera en ella.
    options
        .PublishMessage<BuildingBlocks.Messaging.CampaignsIntegrationEvents.CampaignDispatchResultIntegrationEvent>()
        .ToRabbitExchange("campaigns-results", exchange => exchange.BindQueue("campaigns-results"));

    options
        .Policies.ForMessagesOfType<IIntegrationEvent>()
        .AddMiddleware(typeof(BuildingBlocks.Web.Tenancy.IntegrationEventTenantMiddleware));
    options.Policies.AddMiddleware(typeof(BuildingBlocks.Web.Tenancy.LocalCommandTenantMiddleware));

    options
        .ListenToRabbitQueue("sms-events", queue => queue.BindExchange("taxvision-events", string.Empty))
        .UseDurableInbox();

    // PB3: las unidades SMS de campaña entran por su exchange directo (clave = canal), no por el fanout.
    rabbit.BindExchange("campaigns-dispatch", ExchangeType.Direct).ToQueue("sms-campaigns", "Sms");
    options.ListenToRabbitQueue("sms-campaigns").UseDurableInbox();
});

builder.Services.AddTaxVisionClientIpForwarding(builder.Configuration);

var app = builder.Build();

// IP real del cliente detras de Cloudflare/Caddy/Gateway (compartido) — primer middleware.
app.UseTaxVisionClientIp();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.UseSwagger();
    app.UseSwaggerUI(c => c.SwaggerEndpoint("/openapi/v1.json", "SMS API v1"));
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
app.UsePlatformOperatorDenialAudit("Sms");
app.UseAuthorization();
app.UseRateLimiter();

app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") });

app.MapControllers();
app.MapPlatformOps();

app.Run();

public partial class Program;
