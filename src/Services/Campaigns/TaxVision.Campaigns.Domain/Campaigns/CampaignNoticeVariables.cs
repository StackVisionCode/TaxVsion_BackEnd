using System.Text.RegularExpressions;

namespace TaxVision.Campaigns.Domain.Campaigns;

/// <summary>Variables de un aviso Push o In-App: solo el nombre. El correo y el teléfono no se muestran en un aviso.</summary>
internal static partial class CampaignNoticeVariables
{
    private static readonly HashSet<string> Allowed = new(StringComparer.OrdinalIgnoreCase)
    {
        "first_name",
        "full_name",
    };

    /// <summary>La primera variable no permitida del texto, o <c>null</c>.</summary>
    public static string? FirstNotAllowed(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return null;

        foreach (Match match in VariableRegex().Matches(text))
        {
            var name = match.Groups[1].Value;
            if (!Allowed.Contains(name))
                return name;
        }
        return null;
    }

    [GeneratedRegex(@"\{\{\s*([a-zA-Z0-9_]+)\s*\}\}")]
    private static partial Regex VariableRegex();
}
