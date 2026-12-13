using TaxVision.Campaigns.Application.Unsubscribes;

namespace TaxVision.Campaigns.Application.Settings.EmailSender;

/// <summary>
/// CA-08 (D-16): cómo sale el correo de campañas de la oficina: From "&lt;Oficina&gt; via TaxOffix", Reply-To de la
/// oficina, y si puede salir (sin dirección postal no sale).
/// </summary>
public sealed record CampaignEmailSenderResponse(
    string? OfficeName,
    string? ReplyTo,
    bool HasPostalAddress,
    string? PostalAddress
);

public sealed record GetCampaignEmailSenderQuery(Guid TenantId);

public static class GetCampaignEmailSenderHandler
{
    public static async Task<CampaignEmailSenderResponse> Handle(
        GetCampaignEmailSenderQuery query,
        IOfficeFooterRefRepository offices,
        CancellationToken ct
    )
    {
        var office = await offices.GetAsync(query.TenantId, ct);
        return new(
            office?.OfficeName,
            office?.ReplyToEmail,
            !string.IsNullOrWhiteSpace(office?.PostalAddress),
            office?.PostalAddress
        );
    }
}
