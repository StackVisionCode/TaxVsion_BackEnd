namespace TaxVision.Campaigns.Domain.Campaigns;

/// <summary>
/// Destinos permitidos del botón de un aviso In-App: pantallas que existen en el portal. Lista cerrada: el autor elige
/// uno y cada frontend lo traduce a su pantalla; nunca hay un enlace libre.
/// </summary>
public enum CampaignInAppAction
{
    Documents = 1,
    Appointments = 2,
    Forms = 3,
    Messages = 4,
}
