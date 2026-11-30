using BuildingBlocks.Results;

namespace BuildingBlocks.Quotas;

/// <summary>Errores de uso del libro. El agotamiento no es un error aquí: es <see cref="QuotaReserveDecision.Exceeded"/>.</summary>
public static class QuotaErrors
{
    public const string InvalidRequestCode = "Quota.InvalidRequest";
    public const string OperationMismatchCode = "Quota.OperationMismatch";
    public const string ReservationNotFoundCode = "Quota.ReservationNotFound";
    public const string ReservationNotOpenCode = "Quota.ReservationNotOpen";
    public const string CommitExceedsReservationCode = "Quota.CommitExceedsReservation";

    public static Error InvalidRequest(string field) =>
        new Error(InvalidRequestCode, "The quota request is not valid.").WithParams(("field", field));

    public static Error OperationMismatch(string key, string operationId) =>
        new Error(
            OperationMismatchCode,
            "This operation was already reserved with a different amount or period."
        ).WithParams(("key", key), ("operationId", operationId));

    public static Error ReservationNotFound(string key, string operationId) =>
        new Error(ReservationNotFoundCode, "No reservation exists for this operation.").WithParams(
            ("key", key),
            ("operationId", operationId)
        );

    public static Error ReservationNotOpen(string key, string operationId, QuotaReservationStatus status) =>
        new Error(ReservationNotOpenCode, "The reservation is no longer open for this action.").WithParams(
            ("key", key),
            ("operationId", operationId),
            ("status", status.ToString())
        );

    public static Error CommitExceedsReservation(string key, long reserved, long actual) =>
        new Error(
            CommitExceedsReservationCode,
            "The committed amount must be between zero and the reserved amount."
        ).WithParams(("key", key), ("reserved", reserved), ("actual", actual));
}
