using BuildingBlocks.Results;
using BuildingBlocks.Web.Results;

namespace TaxVision.FinancialInsights.Api.Results;

/// <summary>Códigos propios de Financial Insights; el resto cae al mapeo común de BuildingBlocks.</summary>
public static class FinancialErrorHttpMapping
{
    public static int ToFinancialHttpStatusCode(this Error error) =>
        error.Code switch
        {
            "Import.BatchNotFound"
            or "Import.DocumentNotFound"
            or "Import.CustomerNotFound"
            or "Import.Movement.NotFound"
            or "Import.Category.NotFound" => StatusCodes.Status404NotFound,
            "Import.FileAlreadyRegistered"
            or "Import.Movement.VersionConflict"
            or "Import.NotRetryable"
            or "Import.InferenceAlreadyAttempted"
            or "Import.InvalidTransition"
            or "Import.TenantImmutable"
            or "Import.Category.LimitReached" => StatusCodes.Status409Conflict,
            "Import.FileNotEligible" or "Import.Movement.ExportTooLarge" => StatusCodes.Status422UnprocessableEntity,
            "Import.FileStatusUnavailable" or "Import.EntitlementsUnavailable" =>
                StatusCodes.Status503ServiceUnavailable,
            "Tenant.Inactive" or "Financial.ModuleUnavailable" or "Financial.PermissionDenied" =>
                StatusCodes.Status403Forbidden,
            _ => error.ToHttpStatusCode(),
        };
}
