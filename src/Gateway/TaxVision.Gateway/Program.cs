using System.Net;
using BuildingBlocks.Infrastructure.SlotGating;
using BuildingBlocks.Platform;
using BuildingBlocks.Web.Common;
using BuildingBlocks.Web.Health;
using BuildingBlocks.Web.Hosting;
using BuildingBlocks.Web.Middleware;
using BuildingBlocks.Web.Observability;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Security;
using BuildingBlocks.Web.Session;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Serilog;
using TaxVision.Gateway.Health;
using TaxVision.Gateway.LoadShedding;
using TaxVision.Gateway.Middleware;
using TaxVision.Gateway.PlatformSystem;
using Yarp.ReverseProxy.Transforms;

var builder = WebApplication.CreateBuilder(args);

// SP-19 (D-98): el token de los enlaces de firma no se escribe en los logs (ruta y destino de YARP).
builder.Host.UseTaxVisionSerilog("gateway", logger => logger.RedactSigningLinkTokens().RedactShareLinkSecrets());
builder.Services.AddBuildingBlocks();
builder.Services.AddSqlSeatSlotGate(builder.Configuration);

// GW-10 — sin override: se deja el default de Kestrel (~28,6 MB). El endpoint con el cuerpo más
// grande que atraviesa el Gateway es POST signature/documents (25 MB), así que el default cubre
// todo con margen. El límite fino por ruta va en ReverseProxy:Routes:*:MaxRequestBodySize.
// CORS explícito para la SPA: los orígenes de las apps de la plataforma salen del dominio vigente en
// PlatformSettings (se leen en cada preflight, así que siguen a un cambio de dominio sin redeploy); los
// de Cors:Origins son los extra (localhost y apps móviles). WebOrigins solo lista los hosts fijos (apex,
// www, app, client), por eso además dejamos pasar bajo HTTPS cualquier subdominio de oficina válido
// ({slug}.{BaseDomain} que no sea reservado) y cualquier host compartido reconocido (admin, api…) con la
// MISMA regla que usa TenantHostGuardMiddleware para resolver el host — así CORS y host-guard no pueden
// discrepar sobre qué host es de quién.
// SP-10: en producción no entran los servidores de desarrollo (localhost con puerto).
var corsOrigins = TaxVision.Gateway.Middleware.CorsOriginPolicy.ForEnvironment(
    builder.Configuration.GetSection("Cors:Origins").Get<string[]>() ?? [],
    builder.Environment.IsDevelopment()
);

// V2-F4-L01: origen de la consola de plataforma, aparte de Cors:Origins (esa lista se compara con el compose).
var consoleOrigins = builder.Configuration.GetSection("Cors:PlatformConsoleOrigins").Get<string[]>() ?? [];
builder.Services.AddCors();
builder
    .Services.AddOptions<Microsoft.AspNetCore.Cors.Infrastructure.CorsOptions>()
    .Configure<IPlatformSettings>(
        (options, platform) =>
            options.AddPolicy(
                "spa",
                policy =>
                    policy
                        .SetIsOriginAllowed(origin =>
                            PlatformSettingsSnapshot.IsOriginIn(origin, corsOrigins)
                            || PlatformSettingsSnapshot.IsOriginIn(origin, consoleOrigins)
                            || PlatformSettingsSnapshot.IsOriginIn(origin, platform.Current.WebOrigins)
                            || platform.Current.IsPlatformHttpsOrigin(origin)
                        )
                        .AllowAnyHeader()
                        .AllowAnyMethod()
                        .AllowCredentials()
                        // Sin esto el navegador oculta estos headers a la SPA en cross-origin y el front no puede
                        // decirle al usuario cuánto esperar tras un 429/503.
                        //
                        // ETag es del mismo tipo de olvido y costaba más de lo que parece: `GET /auth/me/access`
                        // responde 304 si el cliente manda `If-None-Match`, pero el navegador le ocultaba el ETag
                        // a la SPA, así que nunca podía mandarlo y CADA comprobación de acceso bajaba el bootstrap
                        // entero (~140 permissions). Detectado en la QA de B10 contra la flota local.
                        .WithExposedHeaders(
                            "Retry-After",
                            "X-RateLimit-Limit",
                            "X-RateLimit-Remaining",
                            "X-RateLimit-Reset",
                            "X-RateLimit-Policy",
                            "X-RateLimit-Layer",
                            "X-Seat-Slot-Gated",
                            "X-Result-Truncated",
                            "ETag",
                            // La referencia que el front muestra en el genérico de un error; DP-24.
                            "X-Correlation-Id"
                        )
            )
    );

builder.Services.AddTaxVisionJwtAuthentication(builder.Configuration);
builder.Services.AddTaxVisionGatewayRateLimiting(builder.Configuration);
builder.Services.AddLoadShedding(builder.Configuration);
builder.Services.AddTaxVisionOpenTelemetry(builder.Configuration, "gateway");

// GW-06 — el readiness del Gateway es *self*: los 4 HttpEndpointHealthCheck manuales que
// consultaban auth/tenant/customer/cloudstorage se eliminaron. Si /health/ready fallara porque 1 de
// 18 servicios esta caido, el orquestador sacaria el Gateway del balanceador y convertiria una
// degradacion parcial en una caida total. El estado de los upstreams vive en /health/dependencies,
// leido de IProxyStateLookup y devolviendo Degraded, no Unhealthy.
builder
    .Services.AddHealthChecks()
    .AddCheck<ClusterDependenciesHealthCheck>(
        "upstream-clusters",
        failureStatus: HealthStatus.Degraded,
        tags: ["dependencies"]
    );

builder
    .Services.AddReverseProxy()
    .LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"))
    // Re-inyecta hacia cada servicio la IP real ya resuelta (ver ClientIpProxyTransform).
    .AddTransforms(context => context.AddRequestTransform(ClientIpProxyTransform.Apply));

// Tarea 3 (senior) — validación Host↔tenant en el Gateway (TenantHostGuardMiddleware). El resolver
// llama al `by-host` de Auth reusando la MISMA dirección del cluster YARP "auth" (dev localhost,
// docker auth-api), así no se duplica la config del destino. BaseAddress normalizada con "/" final.
builder.Services.Configure<TenantHostGuardOptions>(
    builder.Configuration.GetSection(TenantHostGuardOptions.SectionName)
);

// V2-F5-L12: acceso de solo exportación de una oficina cerrada (apagado por defecto).
builder.Services.Configure<ClosedTenantExportGuardOptions>(
    builder.Configuration.GetSection(ClosedTenantExportGuardOptions.SectionName)
);
builder.Services.Configure<TaxVision.Gateway.Middleware.PlatformRouteGuardOptions>(
    builder.Configuration.GetSection(TaxVision.Gateway.Middleware.PlatformRouteGuardOptions.SectionName)
);

// Qué host es de una oficina sale del dominio vigente de la plataforma (Tenant); el Gateway no usa
// Wolverine, así que se entera de un cambio por el refresco periódico, no por el evento. Por lo mismo, la
// cache host→tenant se revalida sola contra Auth (stale-while-revalidate, ver HostTenantResolver).
builder.Services.AddPlatformSettings(builder.Configuration);
builder.Services.AddSingleton<HostTenantCache>();
builder.Services.TryAddSingleton(TimeProvider.System);
var authClusterAddress =
    builder
        .Configuration.GetSection("ReverseProxy:Clusters:auth:Destinations")
        .GetChildren()
        .FirstOrDefault()
        ?["Address"]
    ?? "http://localhost:5124/";
builder.Services.AddHttpClient<IHostTenantResolver, HostTenantResolver>(client =>
{
    client.BaseAddress = new Uri(authClusterAddress.TrimEnd('/') + "/");
    client.Timeout = TimeSpan.FromSeconds(3);
});

builder.Services.AddTaxVisionClientIpForwarding(builder.Configuration);

// V2-F8-L03: salud, jobs y mensajería de toda la flota para la consola.
builder.Services.AddPlatformSystem(builder.Configuration);

var app = builder.Build();

// IP real del cliente detras de Cloudflare/Caddy/Gateway (compartido) — primer middleware.
app.UseTaxVisionClientIp();

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseSerilogRequestLogging();
app.UseMiddleware<ExceptionHandlingMiddleware>();

app.UseMiddleware<SecurityHeadersMiddleware>();

// GW-01 — antes de CORS y de la autenticación: no tiene sentido gastar validación de token en una
// petición que se va a rechazar, y el 404 debe salir igual con o sin credenciales.
app.UseMiddleware<InternalSurfaceGuardMiddleware>();

app.UseCors("spa");
app.UseAuthentication();

// Token solo-MFA: no sale de /auth/ (Auth decide qué endpoint de MFA acepta).
app.UseMiddleware<TaxVision.Gateway.Middleware.MfaEnrollmentGuardMiddleware>();

// Token «solo aviso» del operador: tampoco sale de /auth/ (DV2-22).
app.UseMiddleware<TaxVision.Gateway.Middleware.OperatorAttestationGuardMiddleware>();

// V2-F5-L12: el token de solo exportación no sale de la lista cerrada de exportaciones.
app.UseMiddleware<ClosedTenantExportGuardMiddleware>();

// CP-09 (D-91): el token de solo descarga del portal no sale de la lista cerrada de descargas.
app.UseMiddleware<ClosedOfficePortalGuardMiddleware>();

// Oficina bloqueada por no pagar: su administrador solo paga, pide la exportación y sale.
app.UseMiddleware<BlockedOfficeGuardMiddleware>();

// V2-F4-L02: las rutas de plataforma solo con el token de la consola, de servicio o (hasta F9) de soporte.
app.UseMiddleware<TaxVision.Gateway.Middleware.PlatformRouteGuardMiddleware>();

// Solo acá: Caddy → Gateway → servicios internos; ningún -api expone ports: públicos. Tráfico M2M
// interno queda exento del gate por ActorType.Service en el propio middleware.
app.UseMiddleware<SeatSlotGateMiddleware>();
app.UseRateLimiter();
app.UseAuthorization();

// Capa 1 (Fase 5 del plan de rate limiting) — después de auth para poder leer tenant_id del JWT
// ya validado; antes de la Capa 3 (TenantPropagationMiddleware) y del ruteo a health checks/YARP.
// La propia excluye /health/* de la medición y del shedding.
app.UseMiddleware<LoadSheddingMiddleware>();
app.UseMiddleware<TenantPropagationMiddleware>();

// Después de UseAuthentication (necesita el tenant_id del JWT ya parseado) y antes del ruteo:
// subdominio no registrado → 404 plano; tenant del JWT ≠ tenant del Host → 403.
app.UseMiddleware<TenantHostGuardMiddleware>();

app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") });
app.MapHealthChecks(
    "/health/dependencies",
    new HealthCheckOptions { Predicate = check => check.Tags.Contains("dependencies") }
);

// YARP solo proxya upgrades de WebSocket si el middleware de WebSockets está en el
// pipeline; sin esto el gateway rechaza el handshake `Upgrade: websocket` con 400 y
// socket.io cae a long-polling (que detrás de Cloudflare se rompe por buffering →
// ping timeout). Debe ir antes de MapReverseProxy.
app.UseWebSockets();

// Antes de YARP: /platform/system/* lo responde el propio Gateway.
app.MapPlatformSystem();

app.MapReverseProxy();

app.Run();
