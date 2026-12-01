namespace TaxVision.Campaigns.Domain.Unsubscribes;

/// <summary>Cómo se dio de baja: el botón del cliente de correo (RFC 8058) o la página de la oficina.</summary>
public enum EmailUnsubscribeSource
{
    OneClick,
    Link,
}
