namespace TaxVision.Mobile.Application.Vehicles;

/// <summary>Sección <c>Mobile:VehiclePhoto</c>. Sin variables obligatorias: los valores por defecto son los del plan.</summary>
public sealed class VehiclePhotoOptions
{
    public const string SectionName = "Mobile:VehiclePhoto";

    /// <summary>Transición: la app actual todavía asocia <c>storage:&lt;guid&gt;</c> en el <c>PUT</c>.</summary>
    public bool AcceptLegacyReference { get; set; } = true;

    /// <summary>Tope duro de vehículos por cliente; se comprueba antes de crear.</summary>
    public int MaxVehiclesPerCustomer { get; set; } = 10;
}
