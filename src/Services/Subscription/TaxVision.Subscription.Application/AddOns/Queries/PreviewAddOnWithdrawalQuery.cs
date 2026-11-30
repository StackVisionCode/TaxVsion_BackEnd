namespace TaxVision.Subscription.Application.AddOns.Queries;

/// <summary>Antes de retirar un add-on: cuántas oficinas lo tienen. No cambia nada.</summary>
public sealed record PreviewAddOnWithdrawalQuery(Guid AddOnDefinitionId);

/// <summary>
/// Oficinas y unidades vigentes del add-on. <see cref="CutsAccess"/> siempre es false: retirar solo deja de venderlo,
/// lo comprado sigue y se renueva.
/// </summary>
public sealed record AddOnWithdrawalPreview(
    Guid AddOnDefinitionId,
    string Code,
    int Offices,
    int Units,
    bool CutsAccess
);
