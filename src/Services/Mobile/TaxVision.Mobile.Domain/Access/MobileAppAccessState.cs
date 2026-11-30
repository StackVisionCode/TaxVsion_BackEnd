namespace TaxVision.Mobile.Domain.Access;

/// <summary>
/// Qué permite el derecho a la app en un momento: todo (<c>Allowed</c>); en gracia, leer y sincronizar lo empezado antes
/// de la pérdida; fuera de ella, nada.
/// </summary>
public sealed record MobileAppAccessState(MobileAppAccessStatus Status, DateTime? LostAtUtc, DateTime? GraceEndsAtUtc)
{
    public static readonly MobileAppAccessState Allowed = new(MobileAppAccessStatus.Allowed, null, null);

    public bool AllowsReading => Status != MobileAppAccessStatus.NotIncluded;

    /// <summary>Altas y cambios que no son de un viaje (vehículos): solo con la app incluida.</summary>
    public bool AllowsWriting => Status == MobileAppAccessStatus.Allowed;

    /// <summary>En gracia solo se registran viajes empezados antes de la pérdida.</summary>
    public bool AllowsTripStartedAt(DateTime startedAtUtc) =>
        Status == MobileAppAccessStatus.Allowed || (Status == MobileAppAccessStatus.Grace && startedAtUtc < LostAtUtc);
}
