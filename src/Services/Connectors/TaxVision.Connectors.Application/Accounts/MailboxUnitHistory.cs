using BuildingBlocks.Quotas;

namespace TaxVision.Connectors.Application.Accounts;

/// <summary>
/// Unidades del libro de un buzón: la viva (reservada o confirmada), si la hay, y cuántas tuvo en total. Cada
/// conexión usa una operación nueva porque el libro no reabre una unidad ya confirmada y liberada.
/// </summary>
public sealed record MailboxUnitHistory(string? LiveOperationId, QuotaReservationStatus? LiveStatus, int Count);
