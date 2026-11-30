namespace TaxVision.Mobile.Domain.Vehicles;

/// <summary>
/// Referencia a la foto del vehículo: la vigente y, mientras se verifica, la pendiente. El archivo lo guarda
/// CloudStorage; aquí solo viven sus ids. Pendiente con fecha nula = en revisión humana: no vence.
/// </summary>
public sealed record VehiclePhoto
{
    /// <summary>Tiempo que se espera el resultado del escaneo antes de dar la pendiente por vencida.</summary>
    public static readonly TimeSpan PendingTimeout = TimeSpan.FromMinutes(10);

    // Una instancia por vehículo: EF no admite un tipo propio compartido entre dueños.
    public static VehiclePhoto Empty => new();

    private VehiclePhoto() { }

    public Guid? CurrentFileId { get; private init; }
    public Guid? PendingFileId { get; private init; }
    public DateTime? PendingRequestedAtUtc { get; private init; }
    public DateTime? UpdatedAtUtc { get; private init; }
    public VehiclePhotoFailure? LastFailure { get; private init; }

    public bool IsPendingUnderReview => PendingFileId is not null && PendingRequestedAtUtc is null;

    internal VehiclePhoto Begin(Guid fileId, DateTime nowUtc) =>
        this with
        {
            PendingFileId = fileId,
            PendingRequestedAtUtc = nowUtc,
            LastFailure = null,
        };

    internal VehiclePhoto Confirm(DateTime nowUtc) =>
        this with
        {
            CurrentFileId = PendingFileId,
            PendingFileId = null,
            PendingRequestedAtUtc = null,
            UpdatedAtUtc = nowUtc,
            LastFailure = null,
        };

    internal VehiclePhoto Discard(VehiclePhotoFailure failure) =>
        this with
        {
            PendingFileId = null,
            PendingRequestedAtUtc = null,
            LastFailure = failure,
        };

    internal VehiclePhoto HoldForReview() => this with { PendingRequestedAtUtc = null };

    internal VehiclePhoto ClearCurrent(DateTime nowUtc) => this with { CurrentFileId = null, UpdatedAtUtc = nowUtc };

    internal VehiclePhoto ClearPending() => this with { PendingFileId = null, PendingRequestedAtUtc = null };
}
