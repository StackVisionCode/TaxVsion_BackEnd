namespace BuildingBlocks.Messaging.PaymentAppIntegrationEvents;

/// <summary>
/// Una cosa cobrada dentro de un cobro de la plataforma con varias (p. ej. pasar a anual: plan, add-ons y asientos).
/// El importe de la línea es cantidad × precio unitario; las líneas suman el total cobrado.
/// </summary>
/// <remarks>
/// <c>TargetKind</c> (Plan | Seat | AddOn) y <c>TargetId</c> dicen a qué pertenece la línea. Los campos del final son
/// opcionales (null en mensajes viejos) y sin idioma: el recibo arma con ellos el texto en el idioma de la oficina, y
/// <c>Description</c> queda en inglés como respaldo. <c>Detail</c> dice qué es, sin traducir: el nombre comercial del
/// plan o del add-on, o el tipo de asiento (<c>ServiceAccount</c>), que el recibo traduce y nunca imprime tal cual.
/// <c>BillingCycle</c> es Monthly | Yearly. <c>DiscountAmountCents</c> es la parte de la línea en el descuento del cobro.
/// <c>DetailEs</c> (PRC-07, opcional) es el nombre comercial en español del catálogo; el recibo lo usa si la oficina está
/// en español y si no, <c>Detail</c>.
/// </remarks>
public sealed record SaaSChargeLine(
    string Description,
    int Quantity,
    long UnitAmountCents,
    string? TargetKind = null,
    Guid? TargetId = null,
    DateTime? PeriodStartUtc = null,
    DateTime? PeriodEndUtc = null,
    string? BillingCycle = null,
    string? Detail = null,
    long? DiscountAmountCents = null,
    string? DetailEs = null
);
