namespace TaxVision.Signature.Application.Quota;

/// <summary>
/// Opciones de la cuota de solicitudes de firma (<c>Signature:Quota</c>). El modo no va aquí: es
/// <c>SignatureQuotaPolicy</c>, en la base.
/// </summary>
public sealed class SignatureQuotaOptions
{
    public const string SectionName = "Signature:Quota";

    /// <summary>Margen tras la fecha programada: pasado sin envío, el job libera la reserva.</summary>
    public double ScheduledReservationMarginHours { get; set; } = 24;
}
