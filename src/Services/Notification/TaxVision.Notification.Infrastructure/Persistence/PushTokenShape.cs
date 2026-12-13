namespace TaxVision.Notification.Infrastructure.Persistence;

/// <summary>
/// F3-01 (CA-21): un token viejo en claro se reconoce por su forma. Los de FCM y web llevan caracteres que un
/// cifrado en base64 nunca tiene (":", "-", "_"); los de APNs son hexadecimales. Lo demás se trata como cifrado.
/// </summary>
internal static class PushTokenShape
{
    public static bool IsLegacyPlain(string stored) =>
        stored.All(char.IsAsciiHexDigit) || stored.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '+' or '/' or '='));
}
