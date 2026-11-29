using BuildingBlocks.Results;
using TaxVision.Subscription.Domain.Catalog;

namespace TaxVision.Subscription.Application.Catalog.PriceChanges;

/// <summary>PRICE-GAP-08: todo cambio de precio lleva motivo; queda en la auditoría y en la edición nueva.</summary>
public static class PriceChangeReason
{
    public static Result Validate(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure(new Error("Catalog.ReasonRequired", "A reason is required to change a price."));

        return reason.Trim().Length > CatalogAuditEntry.MaxReasonLength
            ? Result.Failure(
                new Error(
                    "Catalog.ReasonTooLong",
                    $"The reason must be {CatalogAuditEntry.MaxReasonLength} characters or fewer."
                )
            )
            : Result.Success();
    }
}
