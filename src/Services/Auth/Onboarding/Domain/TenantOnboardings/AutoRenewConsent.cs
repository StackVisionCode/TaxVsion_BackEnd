namespace TaxVision.Auth.Onboarding.Domain.TenantOnboardings;

/// <summary>
/// D-65 (PW-23): evidencia del cobro automático elegido en el alta: el texto exacto de la casilla del landing, la
/// IP y el navegador. Los topes son los del mandato de Subscription, donde termina.
/// </summary>
public sealed record AutoRenewConsent(string? Text, string? IpAddress, string? UserAgent)
{
    public const int MaxTextLength = 4000;
    public const int MaxIpLength = 64;
    public const int MaxUserAgentLength = 500;

    public AutoRenewConsent Normalized() =>
        new(Clean(Text, MaxTextLength), Clean(IpAddress, MaxIpLength), Clean(UserAgent, MaxUserAgentLength));

    private static string? Clean(string? value, int max) =>
        string.IsNullOrWhiteSpace(value) ? null
        : value.Trim() is var trimmed && trimmed.Length > max ? trimmed[..max]
        : value.Trim();
}
