using System.Net;
using System.Text.RegularExpressions;

namespace BuildingBlocks.Infrastructure.Email;

/// <summary>
/// CA-11: los enlaces con token (firma, pago, baja, reset, invitación, enlaces públicos) no pasan por el rastreo de
/// clics del proveedor. SMTP2GO deja sin reescribir el &lt;a&gt; que lleva <c>data-no-track</c> (<c>no-track</c> en
/// su documentación vieja); se ponen los dos. Otros proveedores ignoran el atributo.
/// </summary>
public static class TokenLinkTracking
{
    public const string NoTrackAttributes = "data-no-track no-track";

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(2);
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    private static readonly Regex AnchorTag = new(@"<a\b[^>]*>", Options, RegexTimeout);

    private static readonly Regex Href = new(
        @"\shref\s*=\s*(?:""(?<v>[^""]*)""|'(?<v>[^']*)'|(?<v>[^\s>]+))",
        Options,
        RegexTimeout
    );

    private static readonly Regex AlreadyMarked = new(@"\s(?:data-)?no-track(?=[\s=/>])", Options, RegexTimeout);

    // Segmento opaco: id o token aleatorio (base64url, hex, GUID).
    private static readonly Regex OpaqueSegment = new(@"^[A-Za-z0-9_\-.~=+%]{16,}$", Options, RegexTimeout);

    private static readonly HashSet<string> TokenQueryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "token",
        "t",
        "code",
        "key",
        "secret",
        "sig",
        "signature",
        "hash",
        "otp",
        "pin",
        "ev",
        "r",
        "ticket",
        "invite",
        "invitation",
        "auth",
        "jwt",
        "nonce",
        "state",
        "session",
        "sid",
        "email",
    };

    private static readonly HashSet<string> TokenPathSegments = new(StringComparer.OrdinalIgnoreCase)
    {
        "unsubscribe",
        "unsub",
        "opt-out",
        "optout",
        "reset-password",
        "accept-invitation",
        "confirm-email",
        "activate",
        "magic-link",
        "signature",
        "pay",
        "checkout",
        "public",
    };

    /// <summary>Marca con <see cref="NoTrackAttributes"/> cada &lt;a&gt; cuyo href lleva token.</summary>
    public static string MarkTokenLinks(string html)
    {
        if (string.IsNullOrEmpty(html))
            return html;

        return AnchorTag.Replace(
            html,
            tag =>
            {
                var value = tag.Value;
                if (AlreadyMarked.IsMatch(value))
                    return value;

                var href = Href.Match(value);
                if (!href.Success || !IsTokenLink(WebUtility.HtmlDecode(href.Groups["v"].Value)))
                    return value;

                var end = IsSelfClosing(value) ? value.Length - 2 : value.Length - 1;
                var head = value[..end].TrimEnd();
                return $"{head} {NoTrackAttributes}{value[end..]}";
            }
        );
    }

    /// <summary>
    /// Enlace http(s) con token: parámetro de consulta sensible (o que termina en "token"), ruta de un flujo con
    /// token, o un segmento opaco largo. Si la URL no se puede leer, se trata como con token.
    /// </summary>
    public static bool IsTokenLink(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return false;

        var trimmed = url.Trim();
        var isHttp =
            trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        if (!isHttp)
            return false;

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
            return true;

        return HasTokenQuery(uri.Query) || uri.AbsolutePath.Split('/').Any(IsTokenSegment);
    }

    // "/>" solo cierra si no es la barra final de un href sin comillas.
    private static bool IsSelfClosing(string tag) =>
        tag.Length >= 3 && tag.EndsWith("/>", StringComparison.Ordinal) && tag[^3] is ' ' or '\t' or '"' or '\'';

    private static bool HasTokenQuery(string query) =>
        query
            .TrimStart('?')
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(pair => Uri.UnescapeDataString(pair.Split('=', 2)[0]).Trim())
            .Any(name => TokenQueryNames.Contains(name) || name.EndsWith("token", StringComparison.OrdinalIgnoreCase));

    private static bool IsTokenSegment(string segment)
    {
        if (segment.Length == 0)
            return false;
        if (TokenPathSegments.Contains(segment))
            return true;
        if (!OpaqueSegment.IsMatch(segment))
            return false;

        // Un slug de palabras (minúsculas sin dígitos) no es token.
        return segment.Any(char.IsDigit) || (segment.Any(char.IsUpper) && segment.Any(char.IsLower));
    }
}
