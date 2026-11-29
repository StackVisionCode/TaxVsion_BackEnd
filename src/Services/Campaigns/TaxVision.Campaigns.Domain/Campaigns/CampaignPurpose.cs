namespace TaxVision.Campaigns.Domain.Campaigns;

/// <summary>
/// Para qué es la campaña. Decide el consentimiento de Push e In-App: un aviso de la oficina llega por defecto y una
/// promoción solo a quien la activó. Se persiste como <c>int</c>; las campañas anteriores quedan sin propósito.
/// </summary>
public enum CampaignPurpose
{
    OfficeUpdate = 1,
    Promotion = 2,
}
