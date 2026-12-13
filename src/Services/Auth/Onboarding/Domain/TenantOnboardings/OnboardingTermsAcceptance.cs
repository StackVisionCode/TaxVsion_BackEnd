namespace TaxVision.Auth.Onboarding.Domain.TenantOnboardings;

/// <summary>
/// PW-24 (D-20): los Términos que el comprador aceptó en el landing antes de pagar: versión, huella del texto, IP y
/// navegador. La fecha la pone el alta.
/// </summary>
public sealed record OnboardingTermsAcceptance(
    Guid TermsVersionId,
    string ContentHash,
    string? IpAddress,
    string? UserAgent
)
{
    public const int MaxIpLength = 45;
    public const int MaxUserAgentLength = 500;

    public string? CleanIp => Clean(IpAddress, MaxIpLength);
    public string? CleanUserAgent => Clean(UserAgent, MaxUserAgentLength);

    private static string? Clean(string? value, int max) =>
        string.IsNullOrWhiteSpace(value) ? null
        : value.Trim() is var trimmed && trimmed.Length > max ? trimmed[..max]
        : value.Trim();
}
