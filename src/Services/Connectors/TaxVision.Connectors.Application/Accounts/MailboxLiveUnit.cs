using BuildingBlocks.Quotas;

namespace TaxVision.Connectors.Application.Accounts;

/// <summary>Unidad viva del libro (reservada o usada) de un buzón.</summary>
public sealed record MailboxLiveUnit(Guid AccountId, string OperationId, QuotaReservationStatus Status);
