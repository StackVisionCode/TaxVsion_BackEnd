using System.Text.RegularExpressions;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace BuildingBlocks.Web.Observability;

/// <summary>
/// Pieza opcional. Tapa en el log lo que abre un enlace compartido (<c>/storage/public/{token}</c>): el token,
/// los pases temporales, la contraseña y el correo del destinatario. Solo la usa quien la registra.
/// </summary>
public static partial class ShareLinkSecretRedaction
{
    public const string Mask = "***";

    public static LoggerConfiguration RedactShareLinkSecrets(this LoggerConfiguration logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        return logger.Enrich.With(new ShareLinkSecretEnricher());
    }

    public static string Redact(string value)
    {
        if (string.IsNullOrEmpty(value) || !value.Contains("/storage/public/", StringComparison.OrdinalIgnoreCase))
            return value;
        return SecretParameter().Replace(TokenSegment().Replace(value, "${prefix}" + Mask), "${prefix}" + Mask);
    }

    [GeneratedRegex(@"(?<prefix>/storage/public/)[^/?#\s""]+", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex TokenSegment();

    [GeneratedRegex(
        @"(?<prefix>[?&](?:password|unlock|grant|email)=)[^&#\s""]+",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase
    )]
    private static partial Regex SecretParameter();

    private sealed class ShareLinkSecretEnricher : ILogEventEnricher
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
