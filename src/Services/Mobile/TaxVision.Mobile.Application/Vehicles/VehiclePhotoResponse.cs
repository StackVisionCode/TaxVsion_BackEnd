using TaxVision.Mobile.Domain.Vehicles;

namespace TaxVision.Mobile.Application.Vehicles;

/// <summary>
/// Estado de la foto (campo <c>vehiclePhoto</c>). <c>FileId</c> es siempre la vigente, la que se puede mostrar;
/// <c>Status</c> describe la última subida. Null cuando no hay nada que contar.
/// </summary>
public sealed record VehiclePhotoResponse(Guid? FileId, string Status, string? FailureCode, DateTime? UpdatedAt)
{
    public const string None = "none";
    public const string Processing = "processing";
    public const string InReview = "in_review";
    public const string Ready = "ready";
    public const string Failed = "failed";

    public static VehiclePhotoResponse? From(VehiclePhoto photo)
    {
        var status = StatusOf(photo);
        if (status == None && photo.UpdatedAtUtc is null)
            return null;
        var failure = status == Failed ? FailureCodeOf(photo.LastFailure) : null;
        return new VehiclePhotoResponse(photo.CurrentFileId, status, failure, photo.UpdatedAtUtc);
    }

    private static string StatusOf(VehiclePhoto photo) =>
        photo switch
        {
            { PendingFileId: not null, IsPendingUnderReview: true } => InReview,
            { PendingFileId: not null } => Processing,
            { LastFailure: not null } => Failed,
            { CurrentFileId: not null } => Ready,
            _ => None,
        };

    public static string? FailureCodeOf(VehiclePhotoFailure? failure) =>
        failure switch
        {
            VehiclePhotoFailure.Infected => "infected",
            VehiclePhotoFailure.Blocked => "blocked",
            VehiclePhotoFailure.Rejected => "rejected",
            VehiclePhotoFailure.StorageFull => "storage_full",
            VehiclePhotoFailure.TimedOut => "timed_out",
            _ => null,
        };
}
