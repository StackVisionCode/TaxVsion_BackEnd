using BuildingBlocks.Common;
using TaxVision.Mobile.Domain.Vehicles;

namespace TaxVision.Mobile.Application.Vehicles.Abstractions;

public interface IVehicleRepository
{
    Task<Vehicle?> FindAsync(Guid tenantId, Guid customerId, Guid id, CancellationToken ct);
    Task<PagedResult<Vehicle>> ListAsync(Guid tenantId, Guid customerId, int page, int size, CancellationToken ct);
    Task ClearDefaultAsync(Guid tenantId, Guid customerId, DateTime nowUtc, CancellationToken ct);

    /// <summary>Vehículos del cliente, para el límite que se comprueba antes de crear.</summary>
    Task<int> CountAsync(Guid tenantId, Guid customerId, CancellationToken ct);

    /// <summary>Vehículo del cliente cuya foto vigente o pendiente es ese archivo.</summary>
    Task<Vehicle?> FindByPhotoFileAsync(Guid tenantId, Guid customerId, Guid fileId, CancellationToken ct);

    /// <summary>Vehículo de la oficina cuya foto vigente o pendiente es ese archivo (el evento no trae cliente).</summary>
    Task<Vehicle?> FindByPhotoFileAsync(Guid tenantId, Guid fileId, CancellationToken ct);

    /// <summary>Vehículos del cliente que tienen alguna foto, vigente o pendiente.</summary>
    Task<IReadOnlyList<Vehicle>> ListWithPhotosAsync(Guid tenantId, Guid customerId, CancellationToken ct);

    void Add(Vehicle vehicle);
    void Remove(Vehicle vehicle);
}
