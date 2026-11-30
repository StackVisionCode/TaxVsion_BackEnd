using System.Text.RegularExpressions;
using BuildingBlocks.Messaging.PaymentAppIntegrationEvents;
using BuildingBlocks.TimeZones;
using BuildingBlocks.TimeZones.Formatting;

namespace TaxVision.Documents.Application.Generations.SaaSReceipt;

/// <summary>
/// Lo que dice cada línea del recibo en el idioma de la oficina (PRC-03): nombre comercial y, debajo, ciclo y
/// período cubierto («Yearly · Nov 29, 2026 – Nov 29, 2027», «Monthly · Prorated through Dec 15, 2026»).
/// Nunca imprime un código interno ni el nombre de un enum, tampoco en líneas viejas que aún los traigan.
/// </summary>
public static partial class SaaSReceiptLineText
{
    private const string PlanKind = "Plan";
    private const string SeatKind = "Seat";
    private const string AddOnKind = "AddOn";

    // Tipo de asiento → (inglés, español).
    private static readonly Dictionary<string, (string English, string Spanish)> Seats = new(
        StringComparer.OrdinalIgnoreCase
    )
    {
        ["Standard"] = ("Standard seat", "Asiento estándar"),
        ["Portal"] = ("Client portal seat", "Asiento del portal del cliente"),
        ["Signature"] = ("Signature seat", "Asiento de firma"),
        ["ReadOnly"] = ("Read-only seat", "Asiento de solo lectura"),
        ["ServiceAccount"] = ("Service account seat", "Asiento de cuenta de servicio"),
    };

    public static string Name(SaaSChargeLine line, string? language)
    {
        var spanish = SaaSReceiptText.IsSpanish(language);
        return line.TargetKind switch
        {
            SeatKind => SeatLabel(SeatTypeOf(line), spanish),
            PlanKind => PlanName(line, spanish),
            AddOnKind => SpanishName(line, spanish) ?? AddOnName(line) ?? (spanish ? "Complemento" : "Add-on"),
            _ => line.Description,
        };
    }

    /// <summary>Ciclo y período de la línea; vacío si no trae ninguno (cobros de antes).</summary>
    public static string Detail(SaaSChargeLine line, string? language, string? timeZoneId)
    {
        var parts = new[] { CycleLabel(line.BillingCycle, language), Period(line, language, timeZoneId) };
        return string.Join(" · ", parts.Where(part => part.Length > 0));
    }

    private static string SeatLabel(string? seatType, bool spanish) =>
        seatType is not null && Seats.TryGetValue(seatType, out var label)
            ? (spanish ? label.Spanish : label.English)
            : (spanish ? "Asiento adicional" : "Additional seat");

    // El tipo viaja en Detail; en líneas viejas, en la descripción ("ServiceAccount seat" o "Service account seat").
    private static string? SeatTypeOf(SaaSChargeLine line)
    {
        if (!string.IsNullOrWhiteSpace(line.Detail))
            return line.Detail.Trim();

        var description = line.Description.Trim();
        foreach (var (type, label) in Seats)
        {
            if (label.English.Equals(description, StringComparison.OrdinalIgnoreCase))
                return type;
        }

        return description.EndsWith(" seat", StringComparison.OrdinalIgnoreCase) ? description[..^5] : null;
    }

    // PRC-07: en español, el nombre del catálogo en español si la línea lo trae.
    private static string? SpanishName(SaaSChargeLine line, bool spanish) =>
        spanish && !string.IsNullOrWhiteSpace(line.DetailEs) ? line.DetailEs.Trim() : null;

    private static string PlanName(SaaSChargeLine line, bool spanish)
    {
        var name =
            SpanishName(line, spanish)
            ?? (!string.IsNullOrWhiteSpace(line.Detail) ? line.Detail.Trim() : LegacyPlanName(line.Description));
        if (name is null)
            return spanish ? "Plan de suscripción" : "Subscription plan";
        return spanish ? $"Plan {name}" : $"{name} plan";
    }

    // Líneas viejas: "Enterprise plan" → "Enterprise"; una etiqueta genérica o un código no son un nombre.
    private static string? LegacyPlanName(string description)
    {
        var trimmed = description.Trim();
        if (!trimmed.EndsWith(" plan", StringComparison.OrdinalIgnoreCase))
            return null;
        var name = trimmed[..^5].Trim();
        return
            name.Length == 0 || LooksLikeCode(name) || name.Equals("Subscription", StringComparison.OrdinalIgnoreCase)
            ? null
            : name;
    }

    private static string? AddOnName(SaaSChargeLine line)
    {
        if (!string.IsNullOrWhiteSpace(line.Detail))
            return line.Detail.Trim();
        var description = line.Description.Trim();
        return LooksLikeCode(description) || description.Equals("Add-on", StringComparison.OrdinalIgnoreCase)
            ? null
            : description;
    }

    private static string CycleLabel(string? cycle, string? language)
    {
        var spanish = SaaSReceiptText.IsSpanish(language);
        return cycle?.Trim().ToLowerInvariant() switch
        {
            "monthly" => spanish ? "Mensual" : "Monthly",
            "quarterly" => spanish ? "Trimestral" : "Quarterly",
            "yearly" or "annual" => spanish ? "Anual" : "Yearly",
            _ => string.Empty,
        };
    }

    private static string Period(SaaSChargeLine line, string? language, string? timeZoneId)
    {
        if (line.PeriodEndUtc is not { } end)
            return string.Empty;

        var spanish = SaaSReceiptText.IsSpanish(language);
        var zone = ResolvedTimeZone.Resolve(timeZoneId);
        var endText = ZonedTimeFormatter.Date(end, zone, language);
        if (line.PeriodStartUtc is not { } start || IsProrated(start, end, line.BillingCycle))
            return spanish ? $"Prorrateado hasta el {endText}" : $"Prorated through {endText}";

        return $"{ZonedTimeFormatter.Date(start, zone, language)} – {endText}";
    }

    // Un tramo más corto que el ciclo completo (con un día de margen) es un prorrateo.
    private static bool IsProrated(DateTime startUtc, DateTime endUtc, string? cycle)
    {
        DateTime? full = cycle?.Trim().ToLowerInvariant() switch
        {
            "monthly" => startUtc.AddMonths(1),
            "quarterly" => startUtc.AddMonths(3),
            "yearly" or "annual" => startUtc.AddYears(1),
            _ => null,
        };
        return full is { } fullEnd && endUtc < fullEnd.AddDays(-1);
    }

    private static bool LooksLikeCode(string value) => CodePattern().IsMatch(value);

    // "storage.extra_100gb", "pro", "seat-standard": minúsculas con separadores y sin espacios.
    [GeneratedRegex("^[a-z0-9]+([._-][a-z0-9]+)*$")]
    private static partial Regex CodePattern();
}
