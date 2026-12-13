using TaxVision.Notification.Application.Consumers.Signature;

namespace TaxVision.Notification.Application.Common;

/// <summary>
/// CA-05 (D-88): plantillas de SMS que son códigos de un solo uso (MFA, verificación de teléfono y firma). Sms las
/// manda por el número de códigos, que nunca lleva marketing ni mensajes manuales.
/// </summary>
public static class SmsOneTimeCodeTemplates
{
    public const string AuthOtpCode = "auth.otp_code";

    private static readonly HashSet<string> Keys = new(StringComparer.Ordinal)
    {
        AuthOtpCode,
        SignatureTemplateCatalog.VerificationChallengeKey,
    };

    public static bool IsOneTimeCode(string? templateKey) => templateKey is not null && Keys.Contains(templateKey);
}
