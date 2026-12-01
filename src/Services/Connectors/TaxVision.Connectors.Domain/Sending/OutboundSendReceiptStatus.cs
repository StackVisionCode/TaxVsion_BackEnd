namespace TaxVision.Connectors.Domain.Sending;

public enum OutboundSendReceiptStatus
{
    /// <summary>Reservado; se llamó (o se va a llamar) al proveedor y no hay resultado: no se repite.</summary>
    Pending,
    Sent,

    /// <summary>El proveedor dijo que no salió: se puede reintentar.</summary>
    Failed,
}
