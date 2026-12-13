using System.Text.RegularExpressions;

namespace TaxVision.Auth.Domain.Sessions;

/// <summary>
/// F3-03 (SP-26): navegador y sistema sin números de versión. Una actualización del navegador no cuenta como
/// dispositivo nuevo; otro navegador u otro sistema sí.
/// </summary>
public static partial class DeviceSignature
{
    public static string? Of(string? userAgent) =>
        string.IsNullOrWhiteSpace(userAgent) ? null : Versions().Replace(userAgent.Trim(), "").ToLowerInvariant();

    [GeneratedRegex(@"[\d._]+")]
    private static partial Regex Versions();
}
