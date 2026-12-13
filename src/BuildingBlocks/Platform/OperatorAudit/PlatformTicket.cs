using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;

namespace BuildingBlocks.Platform.OperatorAudit;

/// <summary>F1-10 (PC-03): ticket de soporte con el que un operador actúa sobre una oficina.</summary>
public static class PlatformTicket
{
    public const string HeaderName = "X-TaxOffix-Ticket";
    public const int MaxLength = 64;

    public static readonly Error Required = new(
        "Platform.TicketRequired",
        "A support ticket is required to act on an office."
    );

    /// <summary>Recortado; null si viene vacío, largo o con caracteres fuera de letras, dígitos y <c>#._-</c>.</summary>
    /// <summary>Acción con resultado sobre una oficina real (no la de plataforma): escritura o lectura sensible.</summary>
    public static bool AppliesTo(Guid? targetTenantId, string outcome) =>
        targetTenantId is { } target && target != Guid.Empty && target != PlatformTenant.Id && outcome == "Succeeded";

    public static string? Normalize(string? raw)
    {
        var trimmed = raw?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > MaxLength)
            return null;
        return trimmed.All(c => char.IsAsciiLetterOrDigit(c) || c is '#' or '.' or '_' or '-') ? trimmed : null;
    }
}
