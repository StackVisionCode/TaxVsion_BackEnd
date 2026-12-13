using System.Text.RegularExpressions;

namespace TaxVision.Sms.Application.Messages.Consumers;

/// <summary>
/// F1-04 (CA-07, TCPA): el SMS de campaña dice qué oficina lo manda y cómo darse de baja.
/// No repite lo que la oficina ya escribió.
/// </summary>
public static partial class CampaignSmsCompliance
{
    public const string OptOutLine = "Reply STOP to opt out.";

    public static string Apply(string body, string? officeName)
    {
        var text = body.Trim();
        if (text.Length == 0)
            return text;

        var office = officeName?.Trim();
        if (!string.IsNullOrEmpty(office) && !text.StartsWith(office, StringComparison.OrdinalIgnoreCase))
            text = $"{office}: {text}";

        if (!StopWord().IsMatch(text))
            text = $"{text} {OptOutLine}";

        return text;
    }

    [GeneratedRegex(@"\bSTOP\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StopWord();
}
