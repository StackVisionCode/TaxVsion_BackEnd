namespace TaxVision.Scribe.Domain.Templates;

/// <summary>
/// SCR-PD (SCR-010): qué variables nunca se guardan como evidencia de un envío. Todo enlace (puede llevar un token de
/// acceso) y todo código de un solo uso. Regla de código, como la política de remitente: no depende de la base.
/// </summary>
public static class TemplateVariableSensitivity
{
    private static readonly HashSet<string> Codes = new(StringComparer.OrdinalIgnoreCase)
    {
        "code",
        "otp_code",
        "meeting_code",
        "access_code",
        "verification_code",
        "password",
        "temporary_password",
    };

    public static bool IsSensitive(string name, VariableType type) =>
        type == VariableType.Url
        || Codes.Contains(name)
        || name.EndsWith("_token", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith("_link", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith("_url", StringComparison.OrdinalIgnoreCase);
}
