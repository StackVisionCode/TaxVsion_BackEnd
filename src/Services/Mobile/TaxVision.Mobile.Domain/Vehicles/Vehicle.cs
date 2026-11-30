using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.Mobile.Domain.Vehicles;

public sealed class Vehicle : TenantEntity
{
    private Vehicle() { }

    public Guid CustomerId { get; private set; }
    public VehicleDetails Details { get; private set; } = null!;
    public bool IsDefault { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }
    public byte[] RowVersion { get; private set; } = [];

    /// <summary>Foto del vehículo (vigente y pendiente). Nunca nula: sin foto es <see cref="VehiclePhoto.Empty"/>.</summary>
    public VehiclePhoto Photo { get; private set; } = VehiclePhoto.Empty;

    public static Result<Vehicle> Create(
        Guid tenantId,
        Guid customerId,
        VehicleDetails details,
        bool isDefault,
        DateTime nowUtc
    )
    {
        if (tenantId == Guid.Empty || customerId == Guid.Empty)
            return Result.Failure<Vehicle>(VehicleErrors.InvalidOwner);
        var vehicle = new Vehicle
        {
            Id = Guid.NewGuid(),
            CustomerId = customerId,
            Details = details,
            IsDefault = isDefault,
            CreatedAtUtc = nowUtc,
            UpdatedAtUtc = nowUtc,
        };
        vehicle.SetTenant(tenantId);
        return Result.Success(vehicle);
    }

    public void Update(VehicleDetails details, bool isDefault, DateTime nowUtc)
    {
        Details = details;
        IsDefault = isDefault;
        UpdatedAtUtc = nowUtc;
    }

    public void ClearDefault(DateTime nowUtc)
    {
        IsDefault = false;
        UpdatedAtUtc = nowUtc;
    }

    /// <summary>Guarda la foto recién subida como pendiente. Reemplaza otra pendiente; la vigente no cambia.</summary>
    public void BeginPhotoChange(Guid fileId, DateTime nowUtc) => Photo = Photo.Begin(fileId, nowUtc);

    /// <summary>La pendiente pasa a vigente. Devuelve la anterior para pedir su borrado.</summary>
    public Result<Guid?> ConfirmPhoto(Guid fileId, DateTime nowUtc)
    {
        if (Photo.PendingFileId != fileId)
            return Result.Failure<Guid?>(VehiclePhotoErrors.Stale);
        var previous = Photo.CurrentFileId;
        Photo = Photo.Confirm(nowUtc);
        return Result.Success(previous);
    }

    /// <summary>Descarta la pendiente si sigue siendo esa. La vigente se conserva.</summary>
    public bool DiscardPendingPhoto(Guid fileId, VehiclePhotoFailure failure)
    {
        if (Photo.PendingFileId != fileId)
            return false;
        Photo = Photo.Discard(failure);
        return true;
    }

    /// <summary>La moderación la dejó en revisión humana: la pendiente deja de vencer.</summary>
    public bool HoldPendingPhotoForReview(Guid fileId)
    {
        if (Photo.PendingFileId != fileId || Photo.IsPendingUnderReview)
            return false;
        Photo = Photo.HoldForReview();
        return true;
    }

    /// <summary>Quita vigente y pendiente. Devuelve los archivos cuyo borrado hay que pedir.</summary>
    public IReadOnlyList<Guid> RemovePhoto(DateTime nowUtc)
    {
        var files = PhotoFiles();
        if (files.Count > 0)
            Photo = Photo.ClearPending().ClearCurrent(nowUtc);
        return files;
    }

    /// <summary>Suelta la referencia a un archivo que ya no existe (borrado desde fuera).</summary>
    public bool ReleasePhotoFile(Guid fileId, DateTime nowUtc)
    {
        if (Photo.CurrentFileId == fileId)
        {
            Photo = Photo.ClearCurrent(nowUtc);
            return true;
        }
        if (Photo.PendingFileId != fileId)
            return false;
        Photo = Photo.ClearPending();
        return true;
    }

    /// <summary>Diez minutos sin resultado y sin revisión humana.</summary>
    public bool IsPendingPhotoExpired(DateTime nowUtc) =>
        Photo.PendingRequestedAtUtc is { } requestedAt && nowUtc - requestedAt >= VehiclePhoto.PendingTimeout;

    /// <summary>Archivos de foto que tiene el vehículo (vigente y pendiente).</summary>
    public IReadOnlyList<Guid> PhotoFiles()
    {
        var files = new List<Guid>(2);
        if (Photo.CurrentFileId is { } current)
            files.Add(current);
        if (Photo.PendingFileId is { } pending)
            files.Add(pending);
        return files;
    }
}
