using System.Globalization;
using TaxVision.Scribe.Domain.Templates;

namespace TaxVision.Scribe.Infrastructure.Rendering;

/// <summary>
/// SCR-PD (SCR-010): evidencia de un render = las variables DECLARADAS por la versión, no sensibles, que mandó el
/// caller. Con la versión (inmutable) reconstruyen el correo sin guardar el HTML ni los enlaces. Acotada.
/// </summary>
internal static class RenderEvidence
{
    public const int MaxValueLength = 200;
    public const int MaxTotalLength = 4000;

    public static IReadOnlyDictionary<string, string>? From(
        EmailTemplateVersion version,
        IReadOnlyDictionary<string, object?> requestVariables
    )
    {
        var evidence = new Dictionary<string, string>(StringComparer.Ordinal);
        var total = 0;
        foreach (var definition in version.VariableDefinitions)
        {
            if (TemplateVariableSensitivity.IsSensitive(definition.Name, definition.Type))
                continue;
            if (!requestVariables.TryGetValue(definition.Name, out var raw) || ToText(raw) is not { } text)
                continue;
            var value = text.Length > MaxValueLength ? text[..MaxValueLength] : text;
            if (total + definition.Name.Length + value.Length > MaxTotalLength)
                break;
            evidence[definition.Name] = value;
            total += definition.Name.Length + value.Length;
        }
        return evidence.Count == 0 ? null : evidence;
    }

    private static string? ToText(object? value) =>
        value switch
        {
            null => null,
            DateTime date => date.ToString("o", CultureInfo.InvariantCulture),
            DateTimeOffset date => date.ToString("o", CultureInfo.InvariantCulture),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString(),
        };
}
