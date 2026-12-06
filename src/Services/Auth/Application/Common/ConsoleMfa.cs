using TaxVision.Auth.Domain.RefreshTokens;

namespace TaxVision.Auth.Application.Common;

/// <summary>
/// En la consola de plataforma el segundo factor es obligatorio siempre: el interruptor de desarrollo
/// (<see cref="MfaOptions.Enforced"/>) no lo apaga ahí.
/// </summary>
public static class ConsoleMfa
{
    public static bool Enforced(SessionSurface surface, bool configured) =>
        configured || surface == SessionSurface.PlatformConsole;
}
