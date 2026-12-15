using System.Net;
using System.Reflection;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using BuildingBlocks.Imaging;
using BuildingBlocks.Infrastructure.Caching;
using BuildingBlocks.Infrastructure.RateLimiting;
using BuildingBlocks.Messaging;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using BuildingBlocks.Permissions;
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
using BuildingBlocks.Web.Tenancy;
using JasperFx.CodeGeneration.Model;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Serilog;
using TaxVision.Auth.Api.Bootstrap;
using TaxVision.Auth.Api.Common;
using TaxVision.Auth.Api.Health;
using TaxVision.Auth.Api.Jobs;
using TaxVision.Auth.Api.Middleware;
using TaxVision.Auth.Api.RateLimiting;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Users.Commands;
using TaxVision.Auth.Infrastructure;
using TaxVision.Auth.Infrastructure.Persistence;
using TaxVision.Auth.Infrastructure.Security;
using TaxVision.Auth.Onboarding.Application.Sagas;
using TaxVision.Auth.Onboarding.Infrastructure;
using TaxVision.Auth.Onboarding.Infrastructure.HttpClients;
using Wolverine;
using Wolverine.EntityFrameworkCore;
using Wolverine.ErrorHandling;
using Wolverine.RabbitMQ;
using Wolverine.SqlServer;
// BuildingBlocks.Infrastructure.RateLimiting expone otro SubscriptionClientOptions (el del lector
// de PlanRateLimits). Acá siempre se quiere el de Onboarding, que trae el BaseUrl usado por el
// health check de downstream.
using SubscriptionClientOptions = TaxVision.Auth.Onboarding.Infrastructure.HttpClients.SubscriptionClientOptions;

var builder = WebApplication.CreateBuilder(args);
builder.Host.UseTaxVisionSerilog("auth-service");
builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);
builder
    .Services.AddControllers()
    .AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()))
    .AddActorTypeAuthorization();
builder.Services.AddOpenApi();
builder.Services.AddSwaggerGen();
builder.Services.AddBuildingBlocks();
builder.Services.AddTimeZoneSelfCheck();
builder.Services.AddRedisCache(builder.Configuration);
builder.Services.AddAuthInfrastructure(builder.Configuration);
builder.Services.AddAuthOnboardingInfrastructure(builder.Configuration);

// Fotos de perfil del staff: 512 px WebP sin metadatos, con tope de decodificaciones simultáneas.
builder.Services.AddAvatarImageNormalizer();

// RateLimit Fase 2 — quotas tier-aware por PlanCode. Flag OFF por default (fail-open a la cuota
// base sin escalar, vía NullTenantPlanCodeReader/NullPlanRateLimitReader de
// AddTieredRateLimiting) hasta rollout coordinado, mismo criterio que Customer/Tenant. Los
// lectores concretos (EfTenantPlanCodeReader/HttpPlanRateLimitReader) y el consumer que mantiene
// la proyección local al día se registran siempre en AddAuthInfrastructure
// (AddRateLimitTierQuotas); acá solo se decide si RateLimitQuotaResolver los usa.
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

// Rate limiting tiered por tenant/usuario (Fase 4.12 del plan) — Auth ya tenía
// IConnectionMultiplexer/IRateCounter registrados desde Fase 0.1 (LoginThrottler), así que
// solo hace falta conectar el evaluador; mismo [RateLimit]/[RateLimitExempt] que el resto
// del monorepo desde Fase 3/4.2.
builder.Services.AddTieredRateLimiting();

// V2-F8-L02: corridas de los jobs en Redis y estado de la mensajería en internal/ops/messaging.
builder.Services.AddPlatformOps(builder.Configuration, "auth");

// Auditoría independiente post-Fase-9 (invariante §4, categoría M) — Auth es uno de los 2
// servicios con al menos una política M (auth.m.onboarding_admin_cancel_refund). Debe registrarse
// DESPUÉS de AddTieredRateLimiting() para ganar sobre el NoOp default (last-registration-wins).
builder.Services.AddScoped<IRateLimitAuditSink, AuthAuditLogRateLimitAuditSink>();

// RBAC Fase 6 — flag para SessionDenylistMiddleware (BuildingBlocks.Web.Session); el reader en sí
// (IAccessTokenDenylist/ISessionDenylistReader) ya se registra en AddAuthInfrastructure.
builder.Services.Configure<BuildingBlocks.Web.Session.SessionDenylistOptions>(
    builder.Configuration.GetSection(BuildingBlocks.Web.Session.SessionDenylistOptions.SectionName)
);

// Orígenes del Landing que pueden leer/escribir la cookie del Account (chequeo de Origin, anti-CSRF).
builder.Services.Configure<AccountSessionOptions>(builder.Configuration.GetSection(AccountSessionOptions.SectionName));

// Auditoría de operadores de plataforma (V2-F2): apagada por defecto.
builder.Services.Configure<BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformAuditOptions>(
    builder.Configuration.GetSection(
        BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformAuditOptions.SectionName
    )
);

// F3-02 (PC-01): en producción el modo Legacy no se puede encender.
builder.Services.Configure<TaxVision.Auth.Application.Platform.AuthorizationMode.PlatformAuthorizationModeOptions>(
    options => options.AllowLegacy = !builder.Environment.IsProduction()
);
builder.Services.Configure<PlatformBootstrapOptions>(
    builder.Configuration.GetSection(PlatformBootstrapOptions.SectionName)
);
builder.Services.AddHostedService<PlatformAdminBootstrapService>();
builder.Services.Configure<PlatformEmergencyAccessOptions>(
    builder.Configuration.GetSection(PlatformEmergencyAccessOptions.SectionName)
);
builder.Services.AddHostedService<PlatformAdminEmergencyAccessService>();
builder.Services.AddHostedService<BreakGlassExpiryService>();

// SP-37: alertas de seguridad de la plataforma (umbrales en la base).
builder.Services.AddHostedService<SecurityAlertMonitorService>();

// DV2-05: vence cada minuto las concesiones de emergencia, una por transacción.
builder.Services.AddHostedService<EmergencyGrantExpiryService>();

// Pedidos de exportación sin respuesta: vuelve a avisar a los operadores.
builder.Services.AddHostedService<TaxVision.Auth.Api.Jobs.OfficeExportReminderService>();

// V2-F3-L03: unidades con transacción y outbox propios para comandos que cambian muchos usuarios.
builder.Services.AddSingleton<
    TaxVision.Auth.Application.Abstractions.IAuthUnitRunner,
    TaxVision.Auth.Api.Jobs.AuthUnitRunner
>();

// DV2-22: solicitudes de firma del aviso, una unidad por operador.
builder.Services.AddScoped<
    TaxVision.Auth.Application.Platform.Attestations.IOperatorAttestationRequestJob,
    OperatorAttestationRequestJob
>();
builder.Services.AddHostedService<SystemRolePermissionsSyncService>();
builder.Services.AddHostedService<PlatformRoleTemplateSeeder>();
builder.Services.AddHostedService<PlatformAuthorizationModeRedisSync>();

// Dominio y marca de la plataforma (Tenant): la resolución de oficinas por Host y los links salen
// de acá. Va junto a ListenForPlatformSettings() en la config de Wolverine.
builder.Services.AddPlatformSettings(builder.Configuration);
builder.Services.AddHostedService<TenantDomainBackfillService>();
builder.Services.AddHostedService<PermissionsBackfillService>();
builder.Services.AddHostedService<SeatSlotProjectionBackfillJob>();

// D-113 (PB-16): redondea la ubicación de las sesiones viejas; empieza en simulación.
builder.Services.Configure<SessionLocationRoundingOptions>(
    builder.Configuration.GetSection(SessionLocationRoundingOptions.SectionName)
);
builder.Services.AddHostedService<SessionLocationRoundingJob>();
builder.Services.AddHostedService<PermissionsReconciliationService>();
builder.Services.AddHostedService<TenantDomainProvisioningPoller>();
builder.Services.AddHostedService<AuthMaintenanceService>();
builder.Services.AddHostedService<ExpiredPermissionDeniesService>();
builder.Services.AddHostedService<OnboardingRetryScheduler>();
builder.Services.AddHostedService<OnboardingRegistrationReminderScheduler>();
builder.Services.Configure<TaxVision.Auth.Onboarding.Application.OnboardingExpirationOptions>(
    builder.Configuration.GetSection(TaxVision.Auth.Onboarding.Application.OnboardingExpirationOptions.SectionName)
);
builder.Services.AddHostedService<OnboardingExpirationJob>();

// D-117 (CP-14): borra las altas vencidas a los 90 días; empieza en simulación.
builder.Services.Configure<IncompleteSignupPurgeOptions>(
    builder.Configuration.GetSection(IncompleteSignupPurgeOptions.SectionName)
);
builder.Services.AddHostedService<IncompleteSignupPurgeJob>();

// OBF-2.7 — orphan detector: pagados sin office-setup después de 24h → evento alerta/metrica.
builder.Services.Configure<TaxVision.Auth.Onboarding.Application.OnboardingOrphanDetectorOptions>(
    builder.Configuration.GetSection(TaxVision.Auth.Onboarding.Application.OnboardingOrphanDetectorOptions.SectionName)
);
builder.Services.AddHostedService<OnboardingOrphanDetectorJob>();

// Retiro con acuse por servicio: marca "Incomplete" lo que pasa del plazo y avisa (opciones en Infrastructure).
builder.Services.AddHostedService<OffboardingRunsSweepJob>();

// Contexto de request (IP/user-agent) para auditoría y sesiones.
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<IRequestContext, RequestContext>();

// SP-27: Turnstile en alta, login (tras 3 fallos) y olvido de contraseña. Sin claves (local) no se exige.
builder.Services.AddTurnstileVerification(builder.Configuration.GetSection("Auth:Turnstile"));
builder.Services.AddScoped<IBotChallengeVerifier, TaxVision.Auth.Api.Security.TurnstileBotChallengeVerifier>();
builder.Services.AddScoped<TaxVision.Auth.Application.Common.BotChallengeGate>();

// Tenant candidato resuelto desde el Host (Fase A3) — ver TenantHostResolutionMiddleware.
builder.Services.AddScoped<IResolvedTenantContext, ResolvedTenantContext>();

builder.Services.AddTaxVisionJwtAuthentication(builder.Configuration);

// SR-03: token del actor reenviado por Customer en los M2M de credenciales del portal.
builder.Services.AddScoped<TaxVision.Auth.Api.Security.ForwardedActorTokenValidator>();
builder.Services.AddScoped<TaxVision.Auth.Api.Security.PortalCredentialActorGate>();

// Autorización por permisos: [HasPermission("users.invite")] ⇒ claim "perm" (BuildingBlocks.
// ActorTypeAuthorization — Fase 3 del plan de autorización por actor type, reemplaza a la copia
// local que tenía este servicio).
builder.Services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();

// Auth es el único de los 17 sin proyección eventual: ya es la fuente de verdad de User/Role, así
// que AuthUserPermissionsProjectionReader resuelve en vivo contra sus propias tablas.
builder.Services.AddScoped<IUserPermissionsProjectionReader, AuthUserPermissionsProjectionReader>();

// H-05 — fuente de permisos de la Capa 2. Revienta al arrancar si hay endpoints con
// [HasPermission] y la config no pide "Projection": el claim `perm` ya no se emite (Fase
// 7.5.10), así que en modo Jwt esos endpoints darían 403 siempre, en silencio.
builder.Services.AddUserPermissionsSource(builder.Configuration, Assembly.GetExecutingAssembly());

// PayFlow (Fase 9) — primer policy M2M-only de Auth, mismo patrón "ServiceOnly" que PaymentApp
// (Fase 8): gatea InternalOnboardingTokensController, invocado por otro servicio (no por Auth).
builder
    .Services.AddAuthorizationBuilder()
    .AddPolicy("ServiceOnly", policy => policy.RequireClaim("actor_type", "Service"));

builder.Services.AddTaxVisionOpenTelemetry(
    builder.Configuration,
    "auth-service",
    TaxVision.Auth.Onboarding.Infrastructure.Observability.OnboardingMetrics.MeterName,
    TaxVision.Auth.Infrastructure.Subscriptions.Observability.SubscriptionAccessMetrics.MeterName,
    TaxVision.Auth.Application.SlotGating.SeatSlotProjectionMetrics.MeterName
);

// Rate limiting para los endpoints públicos de resolución de tenant (Fase A4) —
// partición por IP real (ya normalizada por ForwardedHeadersMiddleware, que corre
// antes en el pipeline). "tenant-recovery" es más estricto: dispara un envío de
// email real y es el vector más atractivo para enumeración de tenants por email.
builder.Services.AddRateLimiter(options =>
{
    // Mismo 429 que el evaluador tiered: Retry-After + body con retryAfterSeconds. Los headers
    // X-RateLimit-* quedan solo en el tiered (atados a tenant/capa, que estos limiters por IP no tienen).
    options.UseTaxVisionRejectionResponse();

    // by-host lo llama la SPA al cargar, y toda una oficina detrás de un NAT comparte la IP.
    options.AddPolicy(
        "tenant-lookup",
        context =>
            TaxVisionRateLimitPartition.GetFixedWindowLimiter(
                PartitionKey(context),
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 120,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                }
            )
    );

    // POST /auth/refresh — antes lo cubría el gate pre-auth del Gateway (10/min por IP): una oficina
    // entera renovando tokens lo agotaba y un 429 en el refresh deslogueaba al usuario. El refresh
    // token es un secreto de alta entropía, así que esto solo frena floods, no fuerza bruta.
    options.AddPolicy(
        "auth-refresh",
        context =>
            TaxVisionRateLimitPartition.GetFixedWindowLimiter(
                PartitionKey(context),
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 120,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                }
            )
    );

    // Sesión del Account del Landing (canjes de vale, refresh y logout por cookie): mismo perfil que el
    // refresh del CRM; el secreto es de alta entropía, esto solo frena floods.
    options.AddPolicy(
        "auth-account-session",
        context =>
            TaxVisionRateLimitPartition.GetFixedWindowLimiter(
                PartitionKey(context),
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 120,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                }
            )
    );

    options.AddPolicy(
        "tenant-recovery",
        context =>
            TaxVisionRateLimitPartition.GetFixedWindowLimiter(
                PartitionKey(context),
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 5,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                }
            )
    );

    // PayFlow (Fase 11) — endpoint anónimo mediador de descarga del recibo (GetOnboardingReceiptDownloadRedirectQuery).
    // El FileId ya funciona como capability opaca; esto sólo acota fuerza bruta contra ese espacio de GUIDs.
    options.AddPolicy(
        "onboarding-receipt-download",
        context =>
            TaxVisionRateLimitPartition.GetFixedWindowLimiter(
                PartitionKey(context),
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 30,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                }
            )
    );

    // Auditoría (gap MinIO/legal-docs) — mismo patrón que onboarding-receipt-download: el Id de
    // TermsVersion ya funciona como capability opaca, esto solo acota fuerza bruta contra ese
    // espacio de GUIDs para el frontend público de onboarding que renderiza ToS/Privacy inline.
    options.AddPolicy(
        "terms-content-download",
        context =>
            TaxVisionRateLimitPartition.GetFixedWindowLimiter(
                PartitionKey(context),
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 30,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                }
            )
    );

    // PayFlow (Fase 13) — endpoints públicos del form de registro (preview/complete/status), límites
    // exactos del plan: preview 30/min, complete 10/min (más estricto, deriva la Saga de provisioning),
    // status 60/min (polling legítimo del frontend mientras la Saga corre).
    options.AddPolicy(
        "onboarding-registration-preview",
        context =>
            TaxVisionRateLimitPartition.GetFixedWindowLimiter(
                PartitionKey(context),
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 30,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                }
            )
    );

    options.AddPolicy(
        "onboarding-registration-complete",
        context =>
            TaxVisionRateLimitPartition.GetFixedWindowLimiter(
                PartitionKey(context),
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 10,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                }
            )
    );

    options.AddPolicy(
        "onboarding-status",
        context =>
            TaxVisionRateLimitPartition.GetFixedWindowLimiter(
                PartitionKey(context),
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 60,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                }
            )
    );

    // Endpoints anónimos que crean estado pesado, un cupo por acción: antes compartían 5/min por IP y un
    // usuario que creaba, pagaba y reintentaba se quedaba sin cupo para cancelar. POST /onboarding inserta
    // el onboarding (5/min corta la creación masiva); checkout y resume crean una Stripe Checkout Session
    // real (10/min admite reintentos legítimos); cancelar no crea nada caro.
    options.AddPolicy(
        "onboarding-create",
        context =>
            TaxVisionRateLimitPartition.GetFixedWindowLimiter(
                PartitionKey(context),
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 5,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                }
            )
    );

    options.AddPolicy(
        "onboarding-checkout",
        context =>
            TaxVisionRateLimitPartition.GetFixedWindowLimiter(
                PartitionKey(context),
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 10,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                }
            )
    );

    options.AddPolicy(
        "onboarding-cancel",
        context =>
            TaxVisionRateLimitPartition.GetFixedWindowLimiter(
                PartitionKey(context),
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 10,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                }
            )
    );

    // El frontend POLLEA reconcile-payment cada pocos segundos al volver del hosted-checkout para
    // detectar la confirmación del pago — NO puede compartir el bucket de checkout (lo
    // agota en ~20s y devuelve 429, rompiendo la confirmación y el reintento del pago). 60/min es
    // holgado para polling, mismo criterio que onboarding-status. Incidente prod 2026-09-16.
    options.AddPolicy(
        "onboarding-payment-poll",
        context =>
            TaxVisionRateLimitPartition.GetFixedWindowLimiter(
                PartitionKey(context),
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 60,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                }
            )
    );

    // PayFlow (Fase 14) — check-y-reserva de subdominio; mismo límite que onboarding-registration-preview
    // (30/min), el frontend puede llamarlo varias veces mientras el usuario tipea.
    options.AddPolicy(
        "onboarding-subdomain-check",
        context =>
            TaxVisionRateLimitPartition.GetFixedWindowLimiter(
                PartitionKey(context),
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 30,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                }
            )
    );

    // Auditoría F22 — OnboardingChallengesController (create/verify/resend del OTP de email) era el
    // único controller anónimo del módulo sin rate-limit HTTP por IP, contradiciendo la propia
    // premisa de F02. Ya tiene throttle de negocio vía ILoginThrottler (contador Redis por
    // email/challenge), pero eso no evita floods baratos a nivel HTTP antes de tocar Redis/SQL.
    // Mismo límite que onboarding-registration-preview: acota sin bloquear reintentos legítimos.
    options.AddPolicy(
        "onboarding-email-challenge",
        context =>
            TaxVisionRateLimitPartition.GetFixedWindowLimiter(
                PartitionKey(context),
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 20,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                }
            )
    );

    static string PartitionKey(HttpContext context) => context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
});

var authRabbitUri = new Uri(
    builder.Configuration["RabbitMq:Uri"] ?? throw new InvalidOperationException("RabbitMq:Uri is missing.")
);
var authRedis = HostPort.Parse(builder.Configuration.GetConnectionString("Redis") ?? "localhost:6379", 6379);

// PayFlow (auditoría F19) — checks HTTP reales contra los 4 downstream M2M de Onboarding, aparte de
// "ready" para no acoplar el liveness/readiness de Auth (k8s probes) a la disponibilidad de otros
// servicios: si Documents está caído, Auth sigue "ready" (puede servir el resto de su API), pero
// /health/downstream lo refleja para alertar sin tumbar el pod. Mismo HttpEndpointHealthCheck que ya
// usa el Gateway contra sus clusters — apunta a /health/ready de cada servicio (valida sus propias
// dependencias, no solo que el proceso responda).
builder.Services.AddHttpClient("taxvision-health", client => client.Timeout = TimeSpan.FromSeconds(5));
var documentsHealthUrl = new Uri(
    new Uri(builder.Configuration[$"{DocumentsClientOptions.SectionName}:BaseUrl"] ?? "http://localhost:5450"),
    "health/ready"
).ToString();
var paymentAppHealthUrl = new Uri(
    new Uri(builder.Configuration[$"{PaymentAppClientOptions.SectionName}:BaseUrl"] ?? "http://localhost:5430"),
    "health/ready"
).ToString();
var tenantHealthUrl = new Uri(
    new Uri(builder.Configuration[$"{TenantClientOptions.SectionName}:BaseUrl"] ?? "http://localhost:5217"),
    "health/ready"
).ToString();
var subscriptionHealthUrl = new Uri(
    new Uri(builder.Configuration[$"{SubscriptionClientOptions.SectionName}:BaseUrl"] ?? "http://localhost:5360"),
    "health/ready"
).ToString();

builder
    .Services.AddHealthChecks()
    .AddDbContextCheck<AuthDbContext>("sql-server", tags: ["ready"])
    .AddCheck<SeatSlotProjectionHealthCheck>(
        "seats-slot-projection",
        failureStatus: HealthStatus.Unhealthy,
        tags: ["ready"]
    )
    .AddCheck("redis", new TcpEndpointHealthCheck(authRedis.Host, authRedis.Port), tags: ["ready"])
    .AddCheck("rabbitmq", new TcpEndpointHealthCheck(authRabbitUri.Host, authRabbitUri.Port), tags: ["ready"])
    .AddTypeActivatedCheck<HttpEndpointHealthCheck>(
        "documents-api",
        failureStatus: HealthStatus.Unhealthy,
        tags: ["payflow-downstream"],
        args: [documentsHealthUrl]
    )
    .AddTypeActivatedCheck<HttpEndpointHealthCheck>(
        "paymentapp-api",
        failureStatus: HealthStatus.Unhealthy,
        tags: ["payflow-downstream"],
        args: [paymentAppHealthUrl]
    )
    .AddTypeActivatedCheck<HttpEndpointHealthCheck>(
        "tenant-api",
        failureStatus: HealthStatus.Unhealthy,
        tags: ["payflow-downstream"],
        args: [tenantHealthUrl]
    )
    .AddTypeActivatedCheck<HttpEndpointHealthCheck>(
        "subscription-api",
        failureStatus: HealthStatus.Unhealthy,
        tags: ["payflow-downstream"],
        args: [subscriptionHealthUrl]
    );

builder.Host.UseWolverine(options =>
{
    options.UseTaxVisionCodeGeneration(builder.Environment, builder.Configuration, typeof(Program).Assembly);
    options.Discovery.IncludeAssembly(typeof(LoginHandler).Assembly);
    options.Discovery.IncludeAssembly(typeof(TenantOnboardingProcessManager).Assembly);
    options.ListenForPlatformSettings();
    options.ServiceLocationPolicy = ServiceLocationPolicy.AllowedButWarn;

    var rabbitUri =
        builder.Configuration["RabbitMq:Uri"] ?? throw new InvalidOperationException("RabbitMq:Uri is missing.");

    var sqlConn =
        builder.Configuration.GetConnectionString("Default")
        ?? throw new InvalidOperationException("Connection string 'Default' is missing.");

    options.UseTaxVisionRabbitMq(rabbitUri);
    options.PersistMessagesWithSqlServer(sqlConn);
    options.Policies.UseDurableOutboxOnAllSendingEndpoints();
    options.UseEntityFrameworkCoreTransactions().WithDbContextAbstraction<IUnitOfWork, AuthDbContext>();
    options.Policies.AutoApplyTransactions();

    // Eventos de dominio de los agregados: se guardan con el commit del handler y sus handlers devuelven los
    // avisos. En serie, para que los avisos de un mismo agregado salgan en el orden del commit.
    options.UseTaxVisionDomainEvents();
    options.LocalQueue(DomainEventDispatchExtensions.DomainEventsQueue).Sequential();

    // Toda cola local durable: lo publicado a un handler propio sobrevive a un reinicio.
    options.UseTaxVisionDurableLocalQueues();

    // RBAC Fase 5 — restaura BuildingBlocks.Web.Tenancy.TenantContext dentro del scope que Wolverine
    // crea para cada handler (bus.InvokeAsync local o consumer de integration event), ver
    // JwtTenantContextMiddleware/LocalCommandTenantMiddleware para el porqué.
    options.Policies.ForMessagesOfType<IIntegrationEvent>().AddMiddleware(typeof(IntegrationEventTenantMiddleware));
    options.Policies.AddMiddleware(typeof(LocalCommandTenantMiddleware));

    // Eventos publicados por Auth
    options.PublishMessage<UserRegisteredIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // Lleva el token de la invitación: va solo a la cola de Notification, nunca al fanout.
    options.PublishMessage<InvitationCreatedIntegrationEvent>().ToRabbitQueue("notification-events");
    options.PublishMessage<UserDeactivatedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<UserReactivatedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // Inv. 08: modo de los cupos de Auth y consumo de clientes con acceso, para Subscription.
    options
        .PublishMessage<BuildingBlocks.Messaging.SubscriptionIntegrationEvents.QuotaEnforcementModeChangedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");
    options
        .PublishMessage<BuildingBlocks.Messaging.SubscriptionIntegrationEvents.TenantUsageSummaryChangedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");
    options.PublishMessage<UserOffboardedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // Retiro con pasos sin acuse vencido el plazo: Notification avisa a quienes gestionan usuarios.
    options.PublishMessage<UserOffboardingIncompleteIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<UserSlotGatedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<UserSlotUnlockedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<UserSlotPriorityOverriddenIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<UserRolesChangedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<RolePermissionsChangedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // Lleva el token de reseteo: va solo a la cola de Notification, nunca al fanout.
    options.PublishMessage<PasswordResetRequestedIntegrationEvent>().ToRabbitQueue("notification-events");
    // Lleva el código MFA: va solo a la cola de Notification, nunca al fanout.
    options.PublishMessage<MfaChallengeRequestedIntegrationEvent>().ToRabbitQueue("notification-events");
    // CP-09 (D-91): lleva el correo del cliente: va solo a la cola de Notification, nunca al fanout.
    options.PublishMessage<ClosedOfficePortalNoticeRequestedIntegrationEvent>().ToRabbitQueue("notification-events");
    // Igual la respuesta al pedido de exportación: lleva el correo de quien lo pidió.
    options.PublishMessage<OfficeExportDecidedIntegrationEvent>().ToRabbitQueue("notification-events");
    options.PublishMessage<OfficeExportRequestedIntegrationEvent>().ToRabbitQueue("notification-events");
    options.PublishMessage<OfficeExportStateChangedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // F1-10 (PC-03): aviso a la oficina de lo que hizo TaxOffix; solo lo atiende Notification.
    options
        .PublishMessage<BuildingBlocks.Messaging.PlatformIntegrationEvents.TaxOffixAccessRecordedIntegrationEvent>()
        .ToRabbitQueue("notification-events");
    options.PublishMessage<SecurityAlertIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // SP-37: alerta de seguridad para los operadores; solo la atiende Notification.
    options.PublishMessage<PlatformSecurityAlertRaisedIntegrationEvent>().ToRabbitQueue("notification-events");
    // Auditoría de operadores: vuelve a Auth por el fanout (PlatformOperatorActionRecordedConsumer).
    options
        .PublishMessage<BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformOperatorActionRecordedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");
    // Modo de autorización de plataforma: vuelve a Auth por el fanout y su consumidor escribe Redis.
    options.PublishMessage<PlatformAuthorizationModeChangedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // Fin de sesión (solo ids): Notification revoca el push de esa sesión.
    options.PublishMessage<SessionEndedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // Aviso del operador (DV2-22): sin texto; Notification manda el correo de la solicitud.
    options.PublishMessage<OperatorNoticePublishedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<OperatorAttestationRequestedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // Incidente de seguridad (DV2-22): un evento por oficina afectada, sin nombres; Notification avisa a sus admins.
    options
        .PublishMessage<SecurityIncidentOfficeNoticeRequestedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");
    // Concesión de emergencia (DV2-05): sin datos personales; Notification avisa a los admins de la oficina.
    options.PublishMessage<EmergencyAccessGrantChangedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<OfficeSessionsRevokedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // PB-08: pedido de borrado de un miembro del equipo (lo consume Customer).
    options.PublishMessage<StaffPrivacyDeletionRequestedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // V2-F5-L11: acuse de la purga de una oficina, para la saga de Tenant.
    options
        .PublishMessage<BuildingBlocks.Messaging.TenantIntegrationEvents.TenantPurgeStepCompletedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");
    // PB-07: acuse del borrado de un cliente (lo consume Customer).
    options
        .PublishMessage<BuildingBlocks.Messaging.CustomerIntegrationEvents.CustomerErasureStepCompletedIntegrationEvent>()
        .ToRabbitExchange("taxvision-events");
    // Lleva el token de cambio de correo: va solo a la cola de Notification, nunca al fanout.
    options.PublishMessage<EmailChangeRequestedIntegrationEvent>().ToRabbitQueue("notification-events");
    options.PublishMessage<UserProfileUpdatedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<TenantRecoveryRequestedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<TenantDomainCreatedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<TenantDomainVerifiedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<TenantDomainActivatedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<TenantDomainDisabledIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<TenantDomainProvisioningFailedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<TenantTermsAcceptedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // Fase A7 — faltaba: se publicaba via TenantSubdomainChangedHandler pero nunca se
    // registro aca, asi que Wolverine nunca lo mandaba a RabbitMQ (se perdia en silencio).
    options.PublishMessage<TenantSubdomainChangedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<TenantDomainReservedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<TenantResolutionFailedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // Lleva el código de alta: va solo a la cola de Notification, nunca al fanout.
    options.PublishMessage<OnboardingOtpRequestedIntegrationEvent>().ToRabbitQueue("notification-events");
    options.PublishMessage<OnboardingRegistrationReadyIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // El comprador declaró un código de referido: Growth registra la atribución por evento (sin M2M de Auth).
    options.PublishMessage<OnboardingReferralDeclaredIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // Lleva el token de reanudación del pago: va solo a la cola de Notification, nunca al fanout.
    options
        .PublishMessage<OnboardingPaymentFailedNotificationRequestedIntegrationEvent>()
        .ToRabbitQueue("notification-events");
    options.PublishMessage<OnboardingReceiptReadyIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // Mantenimiento: completa en PaymentApp los pagos de alta viejos (oficina + recibo).
    options.PublishMessage<OnboardingPaymentLinkReplayedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<OnboardingProvisioningStartedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<OnboardingProvisioningStepFailedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<TenantOnboardingCompletedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // PayFlow (Fase 16) — publicado por CreateTenantOwnerFromOnboardingHandler, no por la Saga.
    options.PublishMessage<TenantOwnerCreatedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // PayFlow (Fase 17) — publicados por CancelAndRefundOnboardingAdminHandler; sin estos registros
    // Wolverine nunca los mandaba a RabbitMQ y toda la compensación (refund Stripe, close tenant,
    // deactivate user, cancel subscription) quedaba silenciosamente muerta en producción — mismo
    // antipatrón que documenta el comentario de TenantSubdomainChangedIntegrationEvent arriba.
    options.PublishMessage<OnboardingRefundRequestedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<OnboardingCancelRequestedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    options.PublishMessage<OnboardingOrphanDetectedIntegrationEvent>().ToRabbitExchange("taxvision-events");
    // Auditoría (gap MinIO/legal-docs) — pedido de guardado a CloudStorage para el documento legal
    // (ToS/Privacy) que PlatformAdmin sube (TermsContentStorageClient). Sin este registro, igual que
    // TenantSubdomainChangedIntegrationEvent/OnboardingRefundRequestedIntegrationEvent arriba, Wolverine
    // no tiene ninguna ruta para el mensaje y lo descarta en silencio — mismo patrón exacto que
    // Documents.Api Program.cs usa para el mismo evento (cola dedicada point-to-point).
    options.PublishMessage<SaveFileRequestedIntegrationEvent>().ToRabbitQueue("cloudstorage-external-uploads");
    // Fotos de perfil reemplazadas/quitadas/huérfanas: borrado por comando punto a punto (CloudStorage
    // verifica dueño User y carpeta Avatars antes de mandarlas a la papelera).
    options.PublishMessage<FilesDeletionRequestedIntegrationEvent>().ToRabbitQueue("cloudstorage-file-deletions");
    // Expiración/Dunning (Fase 3) — Auth resuelve el admin del tenant y republica el email-request para
    // que Notification lo renderice y envíe. Sin esta ruta, Wolverine lo entregaría solo in-process y
    // Notification (otro servicio) nunca se enteraría — mismo antipatrón que los comentarios de arriba.
    options.PublishMessage<TenantSubscriptionEmailRequestedIntegrationEvent>().ToRabbitExchange("taxvision-events");

    // Eventos consumidos (Tenant, Customer, Subscription y el resultado del antivirus de CloudStorage para
    // las fotos de perfil, UserAvatarScanResultConsumer) — misma cola durable.
    options
        .ListenToRabbitQueue(
            "auth-tenant-events",
            queue =>
            {
                queue.BindExchange("taxvision-events", string.Empty);
            }
        )
        .UseDurableInbox();

    options.UseTaxVisionConflictPolicy();
    options.ApplyStandardFailurePolicies();
});

// IP real del cliente + X-Forwarded-Proto/Host detrás de Cloudflare/Caddy/Gateway — compartido.
builder.Services.AddTaxVisionClientIpForwarding(builder.Configuration);

var app = builder.Build();

// Debe ir ANTES de la resolución de tenant por Host, el logging, auth y controllers.
app.UseTaxVisionClientIp();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.UseSwagger();
    app.UseSwaggerUI(options => options.SwaggerEndpoint("/openapi/v1.json", "Auth API v1"));
}

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseSerilogRequestLogging();
app.UseMiddleware<ExceptionHandlingMiddleware>();
if (!app.Environment.IsDevelopment())
    app.UseHttpsRedirection();

// Resuelve el tenant candidato desde el Host (Fase A3). Antes de auth: cubre también
// flujos anónimos (login). Nunca decide autorización — eso lo sigue haciendo el JWT.
app.UseMiddleware<TenantHostResolutionMiddleware>();

app.UseAuthentication();

// CP-09: en la oficina cerrada, MFA y contraseña pendientes solo los completan su cliente y su administrador.
app.UseMiddleware<ClosedOfficeStepsMiddleware>();

// Token solo-MFA: solo puede configurar el segundo factor; todo lo demás da 403 (deniega por defecto).
app.UseMiddleware<MfaEnrollmentGateMiddleware>();

// Token de cambio obligatorio: solo cambiar la contraseña y cerrar sesión (03 §9.1).
app.UseMiddleware<PasswordChangeGateMiddleware>();

// Token «solo aviso» del operador: solo leer y firmar el aviso vigente y cerrar sesión (DV2-22).
app.UseMiddleware<OperatorAttestationGateMiddleware>();

// RBAC Fase 5 — setea BuildingBlocks.Web.Tenancy.TenantContext desde el JWT, para que el
// HasQueryFilter global de AuthDbContext tenga tenant listo. Distinto de
// TenantHostResolutionMiddleware (arriba, pre-auth, resuelve por Host). Va ANTES de
// UseAuthorization(): RBAC Fase 7 (Authorization:PermissionsSource=Projection) resuelve el
// permiso con una consulta tenant-scoped DURANTE la evaluación de [HasPermission], que corre
// dentro del propio middleware de UseAuthorization() — si el tenant context se poblara después,
// esa consulta vería EffectiveTenantId=Guid.Empty y fallaría cerrado (403) para todo el mundo en
// modo Projection. En modo Jwt (default) esto nunca importó porque JwtEmbeddedPermissionsSource
// no toca la base de datos.
app.UseMiddleware<BuildingBlocks.Web.Tenancy.JwtTenantContextMiddleware>();

// PC-15: los 403 a un operador quedan como "Denied" en la auditoría de plataforma.
app.UsePlatformOperatorDenialAudit("Auth");
app.UseAuthorization();
app.UseRateLimiter();

// Revocación inmediata de access tokens de sesiones denylistadas (Redis). RBAC Fase 6 — middleware
// compartido (BuildingBlocks.Web.Session), reemplaza la copia local que tenía Auth.
app.UseMiddleware<BuildingBlocks.Web.Session.SessionDenylistMiddleware>();

// Fase L1.4 — bloquea con 409 a un tenant que no acepto la version vigente del ToS/AUP.
app.UseMiddleware<TermsAcceptanceMiddleware>();

// F0-18: y con 409 a la persona que no aceptó su propio texto.
app.UseMiddleware<UserTermsAcceptanceMiddleware>();

app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") });

// PayFlow (Fase 17) — desglose por dependencia (sql-server/redis/rabbitmq, las mismas registradas
// arriba para "ready") en vez de solo Healthy/Unhealthy.
app.MapHealthChecks(
    "/health/detailed",
    new HealthCheckOptions
    {
        Predicate = check => check.Tags.Contains("ready"),
        ResponseWriter = async (context, report) =>
        {
            context.Response.ContentType = "application/json";
            var payload = new
            {
                status = report.Status.ToString(),
                totalDurationMs = report.TotalDuration.TotalMilliseconds,
                checks = report.Entries.Select(entry => new
                {
                    name = entry.Key,
                    status = entry.Value.Status.ToString(),
                    durationMs = entry.Value.Duration.TotalMilliseconds,
                    description = entry.Value.Description,
                    error = entry.Value.Exception?.Message,
                }),
            };
            await context.Response.WriteAsync(System.Text.Json.JsonSerializer.Serialize(payload));
        },
    }
);

// PayFlow (auditoría F19) — Documents/PaymentApp/Tenant/Subscription en un path SEPARADO de
// /health/ready a propósito: si alguno de los 4 está caído, Auth sigue "ready" para todo lo que no
// depende de ellos (k8s no debería tumbar el pod por esto), pero un operador/dashboard que consulte
// /health/downstream ve el desglose real de qué M2M de Onboarding está fallando.
app.MapHealthChecks(
    "/health/downstream",
    new HealthCheckOptions
    {
        Predicate = check => check.Tags.Contains("payflow-downstream"),
        ResponseWriter = async (context, report) =>
        {
            context.Response.ContentType = "application/json";
            var payload = new
            {
                status = report.Status.ToString(),
                totalDurationMs = report.TotalDuration.TotalMilliseconds,
                checks = report.Entries.Select(entry => new
                {
                    name = entry.Key,
                    status = entry.Value.Status.ToString(),
                    durationMs = entry.Value.Duration.TotalMilliseconds,
                    description = entry.Value.Description,
                    error = entry.Value.Exception?.Message,
                }),
            };
            await context.Response.WriteAsync(System.Text.Json.JsonSerializer.Serialize(payload));
        },
    }
);

app.MapControllers();
app.MapPlatformOps();

app.Run();

public partial class Program;
