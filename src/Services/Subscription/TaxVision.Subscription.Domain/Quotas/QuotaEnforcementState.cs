namespace TaxVision.Subscription.Domain.Quotas;

/// <summary>Modo con que el servicio dueño hace cumplir un cupo vendible (lo publica ese servicio).</summary>
public enum QuotaEnforcementState
{
    /// <summary>No cuenta.</summary>
    Off,

    /// <summary>Cuenta y no bloquea.</summary>
    Measure,

    /// <summary>Cuenta y bloquea al llegar al límite.</summary>
    Enforce,
}
