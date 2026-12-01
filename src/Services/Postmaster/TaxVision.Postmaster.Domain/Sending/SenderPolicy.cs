namespace TaxVision.Postmaster.Domain.Sending;

/// <summary>
/// Espejo de la política de remitente que declara Scribe (SCR-004), más <c>OfficeOnly</c> (correo escrito por una
/// persona desde un buzón elegido). Se guarda como texto en <c>SentMessages.SenderPolicy</c>.
/// </summary>
public enum SenderPolicy
{
    SystemOnly,
    SystemBranded,
    OfficePreferred,
    OfficeOnly,
}
