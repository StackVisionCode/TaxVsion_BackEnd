namespace TaxVision.Postmaster.Domain.Sending;

/// <summary>
/// El estado que ve la persona en "Email activity": une el resultado del envío con lo que contó el
/// proveedor después. Se guarda en <see cref="SentMessage.Activity"/> para que el filtro y la fila
/// usen la misma definición.
/// </summary>
public enum SentMessageActivity
{
    Sending,

    /// <summary>Aceptado por el relay y sin noticias todavía.</summary>
    Sent,
    Deferred,
    Delivered,
    Bounced,
    Complained,
    Failed,
    Suppressed,

    /// <summary>Se llamó al proveedor y no se supo el resultado: no se reenvía; espera la reconciliación.</summary>
    Unconfirmed,

    /// <summary>La reconciliación confirmó que no salió. Lo reenvía una persona desde donde se creó.</summary>
    NotSent,
}
