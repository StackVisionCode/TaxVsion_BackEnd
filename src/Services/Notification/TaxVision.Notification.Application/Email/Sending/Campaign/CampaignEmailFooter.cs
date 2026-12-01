using System.Net;
using BuildingBlocks.Messaging.CampaignsIntegrationEvents;
using TaxVision.Notification.Application.Common;

namespace TaxVision.Notification.Application.Email.Sending.Campaign;

/// <summary>
/// MAIL-02 (SCR-PE): pie obligatorio del correo de campaña (CAN-SPAM): quién lo envía, su dirección postal y el
/// enlace de baja a la página de la oficina; más la URL de baja de un clic para <c>List-Unsubscribe</c>. Todo valor se
/// escapa. Sin token (emisor viejo) no agrega nada: el correo sale como antes. Los correos de servicio no pasan por aquí.
/// </summary>
public static class CampaignEmailFooter
{
    public sealed record Parts(string Html, string Text, string? ListUnsubscribeUrl);

    private static readonly Parts None = new(string.Empty, string.Empty, null);

    public static Parts Build(CampaignDispatchRequestedIntegrationEvent evt, string? tenantHost, PortalOptions portal)
    {
        if (string.IsNullOrWhiteSpace(evt.UnsubscribeToken))
            return None;

        var token = Uri.EscapeDataString(evt.UnsubscribeToken);
        var baseUrl = TenantEmailLinks.StaffBase(tenantHost, portal);
        var pageUrl = $"{baseUrl}/unsubscribe?token={token}";
        var office = string.IsNullOrWhiteSpace(evt.OfficeName) ? null : evt.OfficeName.Trim();
        var address = string.IsNullOrWhiteSpace(evt.OfficePostalAddress) ? null : evt.OfficePostalAddress.Trim();

        return new Parts(
            Html(office, address, pageUrl),
            Text(office, address, pageUrl),
            $"{baseUrl}/campaigns/public/unsubscribe/{token}"
        );
    }

    private static string Html(string? office, string? address, string pageUrl)
    {
        var sender = string.Join(
            " · ",
            new[] { office, address }.Where(v => v is not null).Select(v => WebUtility.HtmlEncode(v))
        );
        var link = WebUtility.HtmlEncode(pageUrl);
        return "<hr style=\"border:none;border-top:1px solid #E4DCCF;margin:28px 0 12px 0;\" />"
            + "<p style=\"font-family:Arial,Helvetica,sans-serif;font-size:12px;line-height:18px;color:#3E5F6B;margin:0;\">"
            + (sender.Length > 0 ? $"{sender}<br />" : string.Empty)
            + $"You're receiving this email because you're a client of this office. <a href=\"{link}\" style=\"color:#3E5F6B;\">Unsubscribe</a>.<br />"
            + $"Recibes este correo porque eres cliente de esta oficina. <a href=\"{link}\" style=\"color:#3E5F6B;\">Cancelar suscripción</a>."
            + "</p>";
    }

    private static string Text(string? office, string? address, string pageUrl) =>
        "\n\n--\n"
        + string.Join(" · ", new[] { office, address }.Where(v => v is not null))
        + $"\nUnsubscribe / Cancelar suscripción: {pageUrl}";
}
