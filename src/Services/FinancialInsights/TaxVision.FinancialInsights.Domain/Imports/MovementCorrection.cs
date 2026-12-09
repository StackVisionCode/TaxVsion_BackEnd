namespace TaxVision.FinancialInsights.Domain.Imports;

/// <summary>Corrección pedida por el staff. Un campo nulo no cambia.</summary>
public sealed record MovementCorrection(
    string? Description = null,
    string? Category = null,
    MovementReviewStatus? Status = null,
    decimal? Amount = null,
    string? Direction = null,
    DateOnly? TransactionDate = null,
    string? Reason = null
);

/// <summary>Nombre de cada campo en el historial. Se guardan como texto: no cambiarlos.</summary>
public static class MovementFields
{
    public const string Description = "description";
    public const string Category = "category";
    public const string Status = "status";
    public const string Amount = "amount";
    public const string Direction = "direction";
    public const string TransactionDate = "transactionDate";
}
