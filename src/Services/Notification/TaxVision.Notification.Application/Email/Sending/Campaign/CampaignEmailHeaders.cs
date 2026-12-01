namespace TaxVision.Notification.Application.Email.Sending.Campaign;

/// <summary>
/// MAIL-02: cabeceras de baja de un clic (RFC 8058) del correo de campaña. Las agregan los dos proveedores (API de
/// SMTP2GO y SMTP) igual.
/// </summary>
public static class CampaignEmailHeaders
{
    public const string ListUnsubscribe = "List-Unsubscribe";
    public const string ListUnsubscribePost = "List-Unsubscribe-Post";

    public static IReadOnlyList<KeyValuePair<string, string>> For(CampaignEmailMessage message) =>
        string.IsNullOrWhiteSpace(message.ListUnsubscribeUrl)
            ? []
            :
            [
                new(ListUnsubscribe, $"<{message.ListUnsubscribeUrl}>"),
                new(ListUnsubscribePost, "List-Unsubscribe=One-Click"),
            ];
}
