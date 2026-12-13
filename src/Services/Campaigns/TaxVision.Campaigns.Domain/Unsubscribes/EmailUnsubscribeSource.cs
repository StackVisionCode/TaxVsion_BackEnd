namespace TaxVision.Campaigns.Domain.Unsubscribes;

/// <summary>Cómo se dio de baja: el botón del cliente de correo (RFC 8058), la página de la oficina o el portal.</summary>
public enum EmailUnsubscribeSource
{
    OneClick,
    Link,

    /// <summary>PB-13: el cliente la apagó en los ajustes del portal.</summary>
    Portal,
}
