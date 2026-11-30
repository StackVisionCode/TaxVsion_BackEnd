namespace BuildingBlocks.Quotas;

/// <summary>Interruptor operativo de cada cuota. Lo cambia el dueño en la configuración del servicio.</summary>
public enum QuotaEnforcementMode
{
    /// <summary>Cuenta siempre y marca lo que habría denegado, sin denegar.</summary>
    Measure,

    /// <summary>Cuenta y deniega al superar el límite.</summary>
    Enforce,
}
