using System.Net;
using BuildingBlocks.Security;
using Microsoft.Extensions.Options;

namespace TaxVision.Postmaster.Infrastructure.Providers.Smtp;

/// <summary>Hosts internos que se dejan conectar por nombre (p. ej. un buzón local de desarrollo). Vacío por defecto.</summary>
public sealed class SmtpHostGuardOptions
{
    public const string SectionName = "Postmaster:SmtpHostGuard";

    public string[] AllowedInternalHosts { get; set; } = [];
}

/// <summary>A dónde conectar: las IP ya validadas, o por nombre si el host está en la lista de configuración.</summary>
public sealed record SmtpConnectTarget(bool Allowed, IReadOnlyList<IPAddress> Addresses);

/// <summary>
/// SSRF al conectar al relay SMTP: resuelve el host y solo deja seguir si todas sus direcciones son públicas
/// (<see cref="OutboundHostGuard"/>). El envío conecta a esas IP, así un cambio de DNS después no cuela una interna.
/// </summary>
public sealed class SmtpHostGuard(
    IOptions<SmtpHostGuardOptions> options,
    Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null
)
{
    private static readonly SmtpConnectTarget Blocked = new(false, []);
    private static readonly SmtpConnectTarget ByName = new(true, []);

    public async Task<SmtpConnectTarget> ResolveAsync(string? host, CancellationToken ct)
    {
        var name = host?.Trim().TrimEnd('.') ?? string.Empty;
        if (name.Length == 0)
            return Blocked;

        if (
            options.Value.AllowedInternalHosts.Any(allowed =>
                string.Equals(allowed, name, StringComparison.OrdinalIgnoreCase)
            )
        )
            return ByName;

        var addresses = await OutboundHostGuard.ResolveAllowedAsync(name, resolve, ct);
        return addresses.Count == 0 ? Blocked : new SmtpConnectTarget(true, addresses);
    }
}
