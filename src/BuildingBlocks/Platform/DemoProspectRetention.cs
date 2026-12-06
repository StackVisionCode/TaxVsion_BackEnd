namespace BuildingBlocks.Platform;

/// <summary>
/// NR-17 (D §1.4, decisión D-04): retención de los registros de envío con datos del prospecto de una demo pública
/// (plantillas <c>demo.*</c>). Siguen a la reserva de Calendar: el correo del código vive 72 h (lo que vive una
/// solicitud sin confirmar) y el resto 24 meses (cuando la demo cerrada se anonimiza). Constantes y no BD: son la
/// política de privacidad publicada, no un tope operativo; cambiarlas pide cambiar también Calendar.
/// </summary>
public static class DemoProspectRetention
{
    /// <summary>Prefijo de las plantillas de la demo pública.</summary>
    public const string TemplatePrefix = "demo.";

    /// <summary>Correo con el código de verificación.</summary>
    public const string VerificationCodeTemplate = "demo.verification_code.v1";

    public static readonly TimeSpan VerificationCodeRetention = TimeSpan.FromHours(72);

    public const int RetentionMonths = 24;

    /// <summary>Cada cuánto corre la limpieza: deja el plazo de 72 h con a lo sumo una hora de holgura.</summary>
    public static readonly TimeSpan SweepInterval = TimeSpan.FromHours(1);
}
