namespace TaxVision.Correspondence.Application.Abstractions;

/// <summary>
/// Token del empleado que hizo el pedido HTTP. Con él CloudStorage decide si ese empleado ve un archivo
/// (asignaciones, archivos privados, reglas por archivo), cosa que el token de servicio se salta (CN-01).
/// <c>null</c> fuera de un pedido de usuario.
/// </summary>
public interface IRequestUserToken
{
    string? Current { get; }
}
