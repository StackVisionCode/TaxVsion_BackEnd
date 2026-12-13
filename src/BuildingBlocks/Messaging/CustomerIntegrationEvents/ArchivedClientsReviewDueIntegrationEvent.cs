using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.CustomerIntegrationEvents;

/// <summary>
/// PB-14 (D-95): revisión mensual. La oficina tiene <c>StaleCount</c> clientes archivados sin actividad desde
/// <c>CutoffUtc</c> (<c>InactiveYears</c> años). Avisa a los administradores con el enlace a la lista; no borra nada.
/// Uno por oficina y mes (<c>Period</c> = yyyyMM).
/// </summary>
[MessageIdentity("customer.archived_clients_review_due.v1")]
public sealed record ArchivedClientsReviewDueIntegrationEvent : IntegrationEvent
{
    public required Guid ReviewId { get; init; }
    public required int Period { get; init; }
    public required int StaleCount { get; init; }
    public required int InactiveYears { get; init; }
    public required DateTime CutoffUtc { get; init; }
}
