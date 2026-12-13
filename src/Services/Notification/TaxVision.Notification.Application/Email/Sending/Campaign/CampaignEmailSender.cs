using System.Net.Mail;
using System.Text.RegularExpressions;

namespace TaxVision.Notification.Application.Email.Sending.Campaign;

/// <summary>
/// CA-08 (D-16): identidad del correo de campañas. Sale desde la dirección de la plataforma con el nombre
/// "&lt;Oficina&gt; via TaxOffix", y las respuestas van a la oficina (Reply-To).
/// </summary>
public static class CampaignEmailSender
{
    public const string DefaultPlatformName = "TaxOffix";

    /// <summary>Nombre visible del From.</summary>
    public static string DisplayName(string? officeName, string? platformName)
    {
        var platform = Clean(platformName);
        if (platform.Length == 0)
            platform = DefaultPlatformName;
        var office = Clean(officeName);
        return office.Length == 0 ? platform : $"{office} via {platform}";
    }

    /// <summary>El remitente elegido sirve de Reply-To solo si es una dirección de correo válida.</summary>
    public static string? ReplyTo(string? senderRef)
    {
        if (string.IsNullOrWhiteSpace(senderRef) || !senderRef.Contains('@'))
            return null;
        return MailAddress.TryCreate(senderRef.Trim(), out var address) && address.DisplayName.Length == 0
            ? address.Address
            : null;
    }

    // Sin saltos de línea ni caracteres que rompan la cabecera.
    private static string Clean(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : Regex.Replace(Regex.Replace(value, "[\"<>]", ""), "\\s+", " ").Trim();
}
