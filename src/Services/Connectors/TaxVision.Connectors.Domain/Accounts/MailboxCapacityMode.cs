namespace TaxVision.Connectors.Domain.Accounts;

/// <summary>Interruptor del tope de buzones. Lo cambia PlatformAdmin en <see cref="MailboxQuotaPolicy"/>.</summary>
public enum MailboxCapacityMode
{
    /// <summary>No llama al libro: conectar y desconectar como antes.</summary>
    Off,

    /// <summary>Cuenta siempre y registra lo que habría denegado, sin denegar.</summary>
    Measure,

    /// <summary>Cuenta y no deja conectar otro buzón al tope.</summary>
    Enforce,
}
