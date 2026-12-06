namespace TaxVision.Subscription.Domain.AddOns;

public enum AddOnStatus
{
    Active,
    PastDue,
    Suspended,
    Cancelled,
    Expired,

    /// <summary>La plataforma pausó sus capacidades: no se cobra, no se renueva ni expira.</summary>
    Paused,
}
