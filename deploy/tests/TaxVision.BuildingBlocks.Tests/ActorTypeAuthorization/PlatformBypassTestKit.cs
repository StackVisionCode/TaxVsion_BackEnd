using BuildingBlocks.Web.ActorTypeAuthorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace TaxVision.BuildingBlocks.Tests.ActorTypeAuthorization;

/// <summary>Piezas de prueba del modo del «pasa todo» (V2-F1-L14).</summary>
internal static class PlatformBypassTestKit
{
    public const string ServiceKey = "Customer";

    public static PlatformBypassMode Mode(
        PlatformBypassLevel level,
        CollectingLogger<PlatformBypassMode>? logger = null
    ) => Mode(new FixedSource(Json(level.ToString())), logger: logger);

    public static PlatformBypassMode Mode(
        IPlatformBypassModeSource source,
        ManualTime? time = null,
        CollectingLogger<PlatformBypassMode>? logger = null,
        string? defaultMode = null,
        IHttpContextAccessor? httpContext = null
    )
    {
        var settings = new Dictionary<string, string?> { ["Authorization:PlatformBypass:ServiceKey"] = ServiceKey };
        if (defaultMode is not null)
            settings["Authorization:PlatformBypass:DefaultMode"] = defaultMode;
        return new PlatformBypassMode(
            new ConfigurationBuilder().AddInMemoryCollection(settings).Build(),
            new AuthorizationMetrics(),
            logger ?? new CollectingLogger<PlatformBypassMode>(),
            source,
            time ?? new ManualTime(),
            httpContext
        );
    }

    public static string Json(string globalMode, string? serviceMode = null) =>
        serviceMode is null
            ? $$$"""{"version":2,"globalMode":"{{{globalMode}}}","serviceModes":{}}"""
            : $$$"""{"version":2,"globalMode":"{{{globalMode}}}","serviceModes":{"{{{ServiceKey}}}":"{{{serviceMode}}}"}}""";

    public sealed class FixedSource(string? value) : IPlatformBypassModeSource
    {
        public string? Value { get; set; } = value;
        public bool Fail { get; set; }
        public int Reads { get; private set; }

        public string? ReadRaw()
        {
            Reads++;
            return Fail ? throw new InvalidOperationException("Redis is down") : Value;
        }
    }

    public sealed class ManualTime : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    public sealed class CollectingLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter
        ) => Messages.Add(formatter(state, exception));
    }
}
