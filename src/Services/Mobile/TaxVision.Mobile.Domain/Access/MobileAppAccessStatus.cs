namespace TaxVision.Mobile.Domain.Access;

/// <summary>Estado calculado del derecho de la oficina a la app del cliente (no se persiste).</summary>
public enum MobileAppAccessStatus
{
    Allowed,
    Grace,
    NotIncluded,
}
