namespace TaxVision.Connectors.Application.Accounts;

/// <summary>
/// Configuración del tope de buzones conectados (<c>Connectors:Quotas:Mailboxes</c>). El modo no va aquí: es
/// <c>MailboxQuotaPolicy</c>, en la base.
/// </summary>
public sealed class MailboxCapacityOptions
{
    public const string SectionName = "Connectors:Quotas:Mailboxes";

    /// <summary>Vida de una reserva sin confirmar: si el alta se corta, el barrido la libera.</summary>
    public int ReservationMinutes { get; set; } = 15;
}
