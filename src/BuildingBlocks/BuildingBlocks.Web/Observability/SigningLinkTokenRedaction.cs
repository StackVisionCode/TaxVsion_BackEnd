using System.Text.RegularExpressions;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace BuildingBlocks.Web.Observability;

/// <summary>
/// SP-19 (D-98): pieza opcional. Tapa el token de los enlaces de firma (<c>/signature/public/{token}</c>,
/// <c>/sign/{token}</c>, <c>/verify/{token}</c>) en cualquier propiedad de texto del log: la ruta del
/// request logging, la URL destino de YARP, etc. Solo la usa quien la registra.
/// </summary>
public static partial class SigningLinkTokenRedaction
{
    public const string Mask = "***";

    public static LoggerConfiguration RedactSigningLinkTokens(this LoggerConfiguration logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        return logger.Enrich.With(new SigningLinkTokenEnricher());
    }

    /// <summary>El texto con el token de cada enlace de firma tapado.</summary>
    public static string Redact(string value) =>
        string.IsNullOrEmpty(value) ? value : TokenSegment().Replace(value, "${prefix}" + Mask);

    // /signature/public/ en cualquier parte; /sign/ y /verify/ solo al inicio de la ruta (o tras el host).
    [GeneratedRegex(
        @"(?<prefix>/signature/public/|(?:^|//[^/\s]+)/(?:sign|verify)/)[^/?#\s""]+",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase
    )]
    private static partial Regex TokenSegment();

    private sealed class SigningLinkTokenEnricher : ILogEventEnricher
    {
        public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
        {
            List<LogEventProperty>? replaced = null;
            foreach (var (name, value) in logEvent.Properties)
            {
                if (value is not ScalarValue { Value: string text })
                    continue;
                var redacted = Redact(text);
                if (redacted != text)
                    (replaced ??= []).Add(new LogEventProperty(name, new ScalarValue(redacted)));
            }

            if (replaced is null)
                return;
            foreach (var property in replaced)
                logEvent.AddOrUpdateProperty(property);
        }
    }
}
