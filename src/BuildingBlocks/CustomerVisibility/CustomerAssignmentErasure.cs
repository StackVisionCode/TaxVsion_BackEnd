using Microsoft.EntityFrameworkCore;

namespace BuildingBlocks.CustomerVisibility;

/// <summary>
/// PB-07: al borrar un cliente, la proyección de asignaciones queda solo con una marca: una fila sin usuario
/// (<see cref="Guid.Empty"/>) y con la versión máxima. El consumer y la reconciliación descartan cualquier snapshot
/// que llegue después, así el cliente borrado no vuelve a aparecer. Opcional: lo usa quien participa en el borrado.
/// </summary>
public static class CustomerAssignmentErasure
{
    /// <summary>Versión de la marca: ningún snapshot la supera.</summary>
    public static readonly DateTime ErasedVersion = DateTime.MaxValue;

    /// <summary>Borra las asignaciones reales del cliente y deja la marca (sin guardar). Devuelve las filas borradas.</summary>
    public static async Task<long> ForgetCustomerAsync(
        DbContext db,
        Guid tenantId,
        Guid customerId,
        CancellationToken ct = default
    )
    {
        var set = db.Set<CustomerAssignmentProjection>();
        long deleted = await set.IgnoreQueryFilters()
            .Where(a => a.TenantId == tenantId && a.CustomerId == customerId && a.UserId != Guid.Empty)
            .ExecuteDeleteAsync(ct);

        var marked = await set.IgnoreQueryFilters()
            .AnyAsync(a => a.TenantId == tenantId && a.CustomerId == customerId && a.UserId == Guid.Empty, ct);
        if (!marked)
            set.Add(CustomerAssignmentProjection.Create(tenantId, customerId, Guid.Empty, ErasedVersion));
        return deleted;
    }
}
