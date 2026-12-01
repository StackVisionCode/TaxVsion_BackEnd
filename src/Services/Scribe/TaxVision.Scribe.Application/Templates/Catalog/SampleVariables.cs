using System.Globalization;
using TaxVision.Scribe.Application.Templates.Seed;
using TaxVision.Scribe.Domain.Templates;

namespace TaxVision.Scribe.Application.Templates.Catalog;

/// <summary>
/// Datos de ejemplo FIJOS para la vista previa del catálogo y de la marca (SCR-PB, seguridad 10): nunca un dato real
/// ni un token real. Los enlaces apuntan a <see cref="SampleLinkBase"/>.
/// </summary>
public static class SampleVariables
{
    public const string SampleLinkBase = "https://example.com/sample/";

    // Fecha tipada como en el cable real: el render la imprime con formato y no en crudo.
    private static Dictionary<string, object?> SampleDate() => new(StringComparer.Ordinal) { ["$date"] = "2026-04-15" };

    private static readonly Dictionary<string, string> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        ["client_name"] = "Alex Sample",
        ["customer_name"] = "Alex Sample",
        ["recipient_name"] = "Alex Sample",
        ["first_name"] = "Alex",
        ["signer_name"] = "Alex Sample",
        ["user_name"] = "Alex Sample",
        ["invoice_number"] = "INV-0001",
        ["amount"] = "$120.00",
        ["amount_due"] = "$120.00",
        ["meeting_title"] = "Tax planning review",
        ["appointment_title"] = "Tax planning review",
        ["document_name"] = "2025 Form 1040.pdf",
        ["request_title"] = "Documents for your 2025 return",
        ["form_name"] = "Client intake",
        ["code"] = "000000",
        ["otp_code"] = "000000",
    };

    public static IReadOnlyDictionary<string, object?> For(NotificationTemplateSeed seed, string? language)
    {
        var variables = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var variable in NotificationTemplateSeedSource.VariablesWithPreheader(seed))
            variables[variable.Name] = Sample(variable.Name, variable.Type, variable.DefaultValue);
        variables["language"] = string.Equals(language, "Es", StringComparison.OrdinalIgnoreCase) ? "Es" : "En";
        variables.Remove("preheader");
        return variables;
    }

    private static object? Sample(string name, VariableType type, string? defaultValue) =>
        type switch
        {
            VariableType.Url => SampleLinkBase + name.ToLowerInvariant(),
            VariableType.Date => SampleDate(),
            VariableType.Number => 1,
            VariableType.Bool => false,
            _ when Named.TryGetValue(name, out var named) => named,
            _ when !string.IsNullOrWhiteSpace(defaultValue) && !defaultValue.Contains("{%", StringComparison.Ordinal) =>
                defaultValue,
            _ => string.Create(CultureInfo.InvariantCulture, $"Sample {name.Replace('_', ' ')}"),
        };
}
