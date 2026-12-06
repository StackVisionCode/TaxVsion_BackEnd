using System.Net;
using System.Net.Sockets;

namespace BuildingBlocks.Security;

/// <summary>
/// Guard SSRF (OWASP API7) para hosts de salida que configura un operador o una oficina (relay SMTP, URL de un
/// proveedor). Rechaza loopback, redes privadas, CGNAT, enlace local, multicast, reservadas, metadatos de nube y
/// nombres de la red interna (sin punto, <c>localhost</c>, <c>.internal</c>, <c>.local</c>). Opcional: solo actúa
/// donde se llama.
/// </summary>
public static class OutboundHostGuard
{
    private static readonly string[] BlockedNames =
    [
        "localhost",
        "metadata",
        "metadata.google.internal",
        "instance-data",
    ];

    private static readonly string[] BlockedSuffixes =
    [
        ".localhost",
        ".local",
        ".internal",
        ".intranet",
        ".lan",
        ".home.arpa",
        ".corp",
    ];

    /// <summary>Validación sin red: IP literal pública o nombre DNS con punto que no sea de la red interna.</summary>
    public static bool IsAllowedHostName(string? host)
    {
        var trimmed = host?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
            return false;

        var literal = trimmed.StartsWith('[') && trimmed.EndsWith(']') ? trimmed[1..^1] : trimmed;
        if (IPAddress.TryParse(literal, out var address))
            return !IsBlockedAddress(address);

        var name = trimmed.TrimEnd('.').ToLowerInvariant();
        if (Uri.CheckHostName(name) != UriHostNameType.Dns || !name.Contains('.'))
            return false;

        return !BlockedNames.Contains(name)
            && !BlockedSuffixes.Any(suffix => name.EndsWith(suffix, StringComparison.Ordinal));
    }

    /// <summary>
    /// Resuelve el host y devuelve sus direcciones solo si todas son públicas (vacío si alguna no lo es o no resuelve).
    /// Conectar a una de estas direcciones, y no al nombre, evita que el DNS cambie entre la validación y la conexión.
    /// </summary>
    public static async Task<IReadOnlyList<IPAddress>> ResolveAllowedAsync(
        string? host,
        Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null,
        CancellationToken ct = default
    )
    {
        if (!IsAllowedHostName(host))
            return [];

        var trimmed = host!.Trim();
        var literal = trimmed.StartsWith('[') && trimmed.EndsWith(']') ? trimmed[1..^1] : trimmed;
        if (IPAddress.TryParse(literal, out var address))
            return [address];

        IPAddress[] addresses;
        try
        {
            addresses = await (resolve ?? Dns.GetHostAddressesAsync)(trimmed.TrimEnd('.'), ct);
        }
        catch (SocketException)
        {
            return [];
        }

        return addresses.Length == 0 || addresses.Any(IsBlockedAddress) ? [] : addresses;
    }

    /// <summary>Dirección de la red propia, reservada o de metadatos.</summary>
    public static bool IsBlockedAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();

        if (IPAddress.IsLoopback(address))
            return true;

        return address.AddressFamily switch
        {
            AddressFamily.InterNetwork => IsBlockedV4(address.GetAddressBytes()),
            AddressFamily.InterNetworkV6 => IsBlockedV6(address),
            _ => true,
        };
    }

    private static bool IsBlockedV4(byte[] b) =>
        b[0] is 0 or 10 or 127
        || b[0] >= 224 // esta red, privada, loopback, multicast y reservada
        || (b[0] == 100 && b[1] is >= 64 and <= 127) // CGNAT
        || (b[0] == 169 && b[1] == 254) // enlace local y metadatos de nube
        || (b[0] == 172 && b[1] is >= 16 and <= 31)
        || (b[0] == 192 && b[1] == 168)
        || (b[0] == 192 && b[1] == 0 && b[2] is 0 or 2) // IETF y documentación
        || (b[0] == 198 && b[1] is 18 or 19) // pruebas de rendimiento
        || (b[0] == 198 && b[1] == 51 && b[2] == 100)
        || (b[0] == 203 && b[1] == 0 && b[2] == 113);

    private static bool IsBlockedV6(IPAddress address)
    {
        if (
            address.Equals(IPAddress.IPv6None)
            || address.IsIPv6LinkLocal
            || address.IsIPv6SiteLocal
            || address.IsIPv6Multicast
        )
            return true;

        var b = address.GetAddressBytes();
        // Únicas locales (fc00::/7, incluye fd00:ec2::254 de AWS).
        if ((b[0] & 0xFE) == 0xFC)
            return true;
        // NAT64 (64:ff9b::/96) y 6to4 (2002::/16) llevan una IPv4 adentro.
        if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xFF && b[3] == 0x9B)
            return IsBlockedV4(b[12..16]);
        if (b[0] == 0x20 && b[1] == 0x02)
            return IsBlockedV4(b[2..6]);
        return false;
    }
}
