namespace TaxVision.Signature.Domain.Quota;

/// <summary>Interruptor de la cuota de solicitudes de firma (lo cambia PlatformAdmin en <see cref="SignatureQuotaPolicy"/>).</summary>
public enum SignatureQuotaMode
{
    /// <summary>No llama al libro: el envío vuelve a no reservar.</summary>
    Off,

    /// <summary>Cuenta siempre y registra lo que habría denegado.</summary>
    Measure,

    /// <summary>Deniega enviar y programar sin cuota.</summary>
    Enforce,
}
