using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace BuildingBlocks.Web.ActorTypeAuthorization;

/// <summary>Modo del «pasa todo» de PlatformAdmin (DV2-11).</summary>
public enum PlatformBypassLevel
{
    /// <summary>Como siempre: el operador pasa sin comprobar.</summary>
    Legacy,

    /// <summary>Pasa igual, pero registra lo que se habría negado.</summary>
    Observe,

    /// <summary>El operador se evalúa como cualquier usuario.</summary>
    Enforce,
}

/// <summary>De dónde sale el valor crudo del modo (JSON que escribe Auth).</summary>
public interface IPlatformBypassModeSource
{
    string? ReadRaw();
}

/// <summary>
/// Lee la clave Redis <see cref="PlatformBypassMode.RedisKey"/> como texto plano (no pasa por <c>ICacheService</c>: ese
/// guarda hashes con prefijo, y Auth escribe la clave cruda para comparar la versión y para que Node la lea).
/// Sin <see cref="IConnectionMultiplexer"/> registrado, no hay valor.
/// </summary>
public sealed class RedisPlatformBypassModeSource(IServiceProvider services) : IPlatformBypassModeSource
{
    public string? ReadRaw()
    {
        var redis = services.GetService<IConnectionMultiplexer>();
        if (redis is null)
            return null;
        var value = redis.GetDatabase().StringGet(PlatformBypassMode.RedisKey);
        return value.IsNullOrEmpty ? null : value.ToString();
    }
}

/// <summary>
/// V2-F1-L14: modo vigente del «pasa todo» para este servicio. Pieza aditiva: sin valor guardado rige
/// <c>Authorization:PlatformBypass:DefaultMode</c> (por defecto <see cref="PlatformBypassLevel.Legacy"/>), así que nada
/// cambia hasta que el Owner lo cambia. Caché en memoria de 30 s; si Redis falla, se queda el último valor conocido.
/// El modo del servicio (<c>Authorization:PlatformBypass:ServiceKey</c>, por defecto el ensamblado de entrada) gana
/// sobre el global.
/// </summary>
public sealed class PlatformBypassMode
{
    public const string RedisKey = "authz:platform-mode";
    public const string WouldDenyEvent = "authz.platform_bypass.would_deny";
    public static readonly TimeSpan CacheDuration = TimeSpan.FromSeconds(30);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly IPlatformBypassModeSource? _source;
    private readonly AuthorizationMetrics _metrics;
    private readonly ILogger<PlatformBypassMode> _logger;
    private readonly TimeProvider _time;
    private readonly IHttpContextAccessor? _httpContext;
    private readonly PlatformBypassLevel _defaultMode;
    private readonly Lock _gate = new();
    private PlatformBypassLevel _current;
    private DateTimeOffset _expiresAt = DateTimeOffset.MinValue;

    public PlatformBypassMode(
        IConfiguration configuration,
        AuthorizationMetrics metrics,
        ILogger<PlatformBypassMode> logger,
        IPlatformBypassModeSource? source = null,
        TimeProvider? time = null,
        IHttpContextAccessor? httpContext = null
    )
    {
        _source = source;
        _httpContext = httpContext;
        _metrics = metrics;
        _logger = logger;
        _time = time ?? TimeProvider.System;
        _defaultMode = TryParse(configuration["Authorization:PlatformBypass:DefaultMode"], out var configured)
            ? configured
            : PlatformBypassLevel.Legacy;
        ServiceKey = configuration["Authorization:PlatformBypass:ServiceKey"] is { Length: > 0 } key
            ? key
            : Assembly.GetEntryAssembly()?.GetName().Name ?? string.Empty;
        _current = _defaultMode;
    }

    public string ServiceKey { get; }

    /// <summary>Modo vigente. Relee como mucho cada 30 s; un solo hilo relee a la vez.</summary>
    public PlatformBypassLevel Current
    {
        get
        {
            var now = _time.GetUtcNow();
            if (now < _expiresAt || !_gate.TryEnter())
                return _current;
            try
            {
                if (now >= _expiresAt)
                {
                    _current = Read();
                    _expiresAt = now + CacheDuration;
                }
                return _current;
            }
            finally
            {
                _gate.Exit();
            }
        }
    }

    /// <summary>Lo que se habría negado en <see cref="PlatformBypassLevel.Observe"/>. Sin PII: ids, ruta y permiso.</summary>
    public void RecordWouldDeny(string layer, Guid? userId, string? permission, string? route)
    {
        _metrics.RecordWouldDeny(layer);
        _logger.LogWarning(
            WouldDenyEvent + " service={Service} layer={Layer} route={Route} permission={Permission} userId={UserId}",
            ServiceKey,
            layer,
            route ?? CurrentRoute(),
            permission,
            userId
        );
    }

    // B3 y B5 no tienen la petición: la ruta sale del endpoint en curso.
    private string? CurrentRoute() => (_httpContext?.HttpContext?.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText;

    private PlatformBypassLevel Read()
    {
        string? raw;
        try
        {
            raw = _source?.ReadRaw();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Platform bypass mode unavailable; keeping {Mode}.", _current);
            return _current;
        }

        if (raw is null)
            return _defaultMode;

        try
        {
            var stored = JsonSerializer.Deserialize<StoredMode>(raw, Json);
            var mode =
                stored?.ServiceModes is not null && stored.ServiceModes.TryGetValue(ServiceKey, out var serviceMode)
                    ? serviceMode
                    : stored?.GlobalMode;
            if (TryParse(mode, out var parsed))
                return parsed;
        }
        catch (JsonException) { }

        _logger.LogWarning("Platform bypass mode has an invalid value; keeping {Mode}.", _current);
        return _current;
    }

    private static bool TryParse(string? value, out PlatformBypassLevel mode) =>
        Enum.TryParse(value, ignoreCase: true, out mode) && Enum.IsDefined(mode) && !int.TryParse(value, out _);

    private sealed record StoredMode(long Version, string? GlobalMode, Dictionary<string, string>? ServiceModes);
}
