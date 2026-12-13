namespace TaxVision.Notification.Application.Email.Sending.Campaign;

/// <summary>
/// MAIL-02: cabeceras de baja de un clic (RFC 8058) del correo de campaña, y CA-08 el Reply-To de la oficina. Las
/// agregan los dos proveedores (API de SMTP2GO y SMTP) igual.
/// </summary>
public static class CampaignEmailHeaders
{
    public const string ListUnsubscribe = "List-Unsubscribe";
    public const string ListUnsubscribePost = "List-Unsubscribe-Post";
    public const string ReplyTo = "Reply-To";

    public static IReadOnlyList<KeyValuePair<string, string>> For(CampaignEmailMessage message)
    {
        var headers = new List<KeyValuePair<string, string>>();
        if (!string.IsNullOrWhiteSpace(message.ListUnsubscribeUrl))
        {
            headers.Add(new(ListUnsubscribe, $"<{message.ListUnsubscribeUrl}>"));
            headers.Add(new(ListUnsubscribePost, "List-Unsubscribe=One-Click"));
        }
        // Solo una dirección ya validada (CampaignEmailSender.ReplyTo).
        if (CampaignEmailSender.ReplyTo(message.ReplyTo) is { } replyTo)
            headers.Add(new(ReplyTo, replyTo));
        return headers;
    }
}
