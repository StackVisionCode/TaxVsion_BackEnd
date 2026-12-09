namespace TaxVision.FinancialInsights.Domain.Imports;

/// <summary>Revisión de un movimiento. Un movimiento excluido se conserva y se ve, pero no suma.</summary>
public enum MovementReviewStatus
{
    NeedsReview = 0,
    Reviewed = 1,
    Excluded = 2,
}
