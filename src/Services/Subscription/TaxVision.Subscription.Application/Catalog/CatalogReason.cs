using BuildingBlocks.Results;
using TaxVision.Subscription.Domain.Catalog;

namespace TaxVision.Subscription.Application.Catalog;

/// <summary>Publicar o retirar algo del catálogo lleva motivo; queda en la auditoría de plataforma.</summary>
public static class CatalogReason
{
    public static Result Validate(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure(new Error("Catalog.ReasonRequired", "A reason is required for this catalog change."));

        return reason.Trim().Length > CatalogAuditEntry.MaxReasonLength
            ? Result.Failure(
                new Error("Catalog.ReasonTooLong", "The reason is too long.").WithParams(
                    ("max", CatalogAuditEntry.MaxReasonLength)
                )
            )
            : Result.Success();
    }
}
