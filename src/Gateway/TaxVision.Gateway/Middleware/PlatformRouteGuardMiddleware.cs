using BuildingBlocks.ActorTypeAuthorization;
using Microsoft.Extensions.Options;

namespace TaxVision.Gateway.Middleware;

/// <summary>V2-F4-L02: Allow no cambia nada, Observe registra y deja pasar, Reject responde 403.</summary>
public enum PlatformRouteGuardMode
{
    Allow,
    Observe,
    Reject,
}

public sealed class PlatformRouteGuardOptions
{
    public const string SectionName = "Gateway:PlatformRoutes";

    public PlatformRouteGuardMode Mode { get; set; } = PlatformRouteGuardMode.Allow;
}

/// <summary>
/// V2-F4-L02: las rutas de plataforma (<c>/*/admin/*</c>, <c>/*/platform/*</c>, <c>/platform/*</c>,
/// <c>/admin/subscription/*</c> y las rutas solo de operador listadas) solo aceptan el token de la consola, el de
/// servicio y, hasta F9, el de la app de soporte. El operador con token del CRM se queda fuera. Sin token decide el
/// servicio.
/// </summary>
public sealed class PlatformRouteGuardMiddleware(
    RequestDelegate next,
    IOptionsMonitor<PlatformRouteGuardOptions> options,
    ILogger<PlatformRouteGuardMiddleware> logger
)
{
    public const string ErrorCode = "Platform.ConsoleRequired";

    // Rutas de plataforma cuyo segmento admin/platform no es el segundo.
    private static readonly string[] DeepPlatformPrefixes =
    [
        "growth/referrals/admin",
        "tasks/forms/platform",
        "auth/onboarding/admin",
        "auth/permissions/admin",
    ];

    // Rutas solo de operador fuera del patrón admin/platform: su [AllowActorTypes] efectivo es solo PlatformAdmin
    // (o + Service). «*» es un segmento y «**» el resto; con verbo, solo ese verbo, porque la misma ruta puede servir
    // a la oficina con otro. PlatformRouteGuardCoverageTests falla si falta una o si una toca una ruta de oficina.
    private static readonly RoutePattern[] OperatorOnlyRoutes =
    [
        // Growth: códigos promocionales y programas de referidos (GET programs/active es compartido).
        .. RoutePattern.Many("growth/codes/**"),
        .. RoutePattern.Many(
            "GET growth/referrals/programs",
            "GET growth/referrals/programs/*",
            "POST growth/referrals/programs",
            "POST growth/referrals/programs/*/activate",
            "POST growth/referrals/programs/*/suspend",
            "PUT growth/referrals/programs/*/policy"
        ),
        // Tenant: directorio, alta, estado y republicación (tenants/current y las marcas son de la oficina).
        .. RoutePattern.Many("tenants", "tenants/status/republish", "tenants/*/status", "tenants/*/status/republish"),
        // Subscription: renovar, suspender y reactivar una oficina (subscriptions/me/* es de la oficina).
        .. RoutePattern.Many(
            "POST subscriptions/*/renew",
            "PATCH subscriptions/*/suspend",
            "PATCH subscriptions/*/reactivate"
        ),
        // Postmaster: proveedor de correo del sistema.
        .. RoutePattern.Many("postmaster/system/provider/**"),
        // Scribe: recursos del sistema y alcance de envío de una plantilla (las versiones son compartidas).
        .. RoutePattern.Many("scribe/system-assets/**", "PUT scribe/templates/*/dispatch-scope"),
        // Tasks: curaduría de la biblioteca de formularios (listar, ver y clonar son de la oficina).
        .. RoutePattern.Many(
            "PUT tasks/forms/library/*/listing",
            "POST tasks/forms/library/*/reviews",
            "GET tasks/forms/templates/*/export"
        ),
        // Wallet: publicar precios.
        .. RoutePattern.Many("POST wallet/pricing/publish"),
        // Auth: publicar versiones de términos (leerlas es anónimo).
        .. RoutePattern.Many("POST auth/onboarding/terms/publish"),
    ];

    public async Task InvokeAsync(HttpContext context)
    {
        var mode = options.CurrentValue.Mode;
        if (
            mode == PlatformRouteGuardMode.Allow
            || context.User.Identity?.IsAuthenticated != true
            || !IsPlatformRoute(context.Request.Method, context.Request.Path)
            || IsAllowedToken(context.User)
        )
        {
            await next(context);
            return;
        }

        if (mode == PlatformRouteGuardMode.Observe)
        {
            logger.LogWarning(
                "Token sin superficie de consola en ruta de plataforma {Method} {Path} (actor {ActorType}, superficie {SessionSurface}).",
                context.Request.Method,
                context.Request.Path.Value,
                context.User.FindFirst(ClaimNames.ActorType)?.Value,
                SessionSurfaceClaim.Of(context.User)
            );
            await next(context);
            return;
        }

        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        await context.Response.WriteAsJsonAsync(
            new { code = ErrorCode, message = "Use the platform console for this action." },
            context.RequestAborted
        );
    }

    public static bool IsPlatformRoute(string method, PathString path)
    {
        var segments = (path.Value ?? string.Empty)
            .Trim('/')
            .ToLowerInvariant()
            .Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || IsOfficeException(segments))
            return false;

        if (segments[0] == "platform")
            return true;
        if (segments.Length >= 2 && segments[0] == "admin" && segments[1] == "subscription")
            return true;
        if (segments.Length >= 2 && segments[1] is "admin" or "platform")
            return true;

        var joined = string.Join('/', segments);
        return DeepPlatformPrefixes.Any(prefix =>
                joined == prefix || joined.StartsWith(prefix + "/", StringComparison.Ordinal)
            ) || OperatorOnlyRoutes.Any(route => route.Matches(method, segments));
    }

    // Excepciones listadas: rutas de oficina bajo admin/, el programa vigente de referidos (lo lee la oficina) y el
    // login propio de la consola (lo decide Auth).
    private static bool IsOfficeException(string[] s) =>
        s is ["auth", "admin", "users", _, "slot-priority"]
        || s is ["growth", "referrals", "programs", "active"]
        || s is ["auth", "admin", "tenants", "me", "seat-slots"]
        || s is ["auth", "platform", "console", ..];

    private static bool IsAllowedToken(System.Security.Claims.ClaimsPrincipal user)
    {
        if (user.FindFirst(ClaimNames.ActorType)?.Value == nameof(ActorType.Service))
            return true;

        var surface = SessionSurfaceClaim.Of(user);
        if (surface is SessionSurfaceClaim.PlatformConsole or SessionSurfaceClaim.SupportMobile)
            return true;

        // Hasta F9: token de la app de soporte emitido antes del claim de superficie.
        return surface is null
            && user.FindFirst(AccessApplication.ClaimName)?.Value == AccessApplication.PlatformSupport;
    }
}

/// <summary>Ruta del guard: verbo opcional y segmentos, con «*» para uno y «**» al final para el resto.</summary>
internal sealed class RoutePattern
{
    private readonly string? _method;
    private readonly string[] _segments;

    private RoutePattern(string? method, string[] segments)
    {
        _method = method;
        _segments = segments;
    }

    public static IEnumerable<RoutePattern> Many(params string[] patterns) => patterns.Select(Parse);

    public static RoutePattern Parse(string pattern)
    {
        var parts = pattern.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        var (method, template) = parts.Length == 2 ? (parts[0].ToUpperInvariant(), parts[1]) : (null, parts[0]);
        return new RoutePattern(method, template.ToLowerInvariant().Split('/', StringSplitOptions.RemoveEmptyEntries));
    }

    public bool Matches(string method, string[] path)
    {
        if (_method is not null && !string.Equals(_method, method, StringComparison.OrdinalIgnoreCase))
            return false;

        for (var i = 0; i < _segments.Length; i++)
        {
            if (_segments[i] == "**")
                return true;
            if (i >= path.Length || (_segments[i] != "*" && _segments[i] != path[i]))
                return false;
        }
        return path.Length == _segments.Length;
    }
}
