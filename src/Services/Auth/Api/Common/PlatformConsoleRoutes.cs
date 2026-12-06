namespace TaxVision.Auth.Api.Common;

/// <summary>
/// V2-F4-L01: rutas de la consola que un token restringido sí puede usar. Lista local de Auth: la de BuildingBlocks
/// no cambia.
/// </summary>
public static class PlatformConsoleRoutes
{
    public const string Enroll = "/auth/platform/console/mfa/enroll";
    public const string Logout = "/auth/platform/console/logout";

    /// <summary>El token de enrolamiento de la consola: enrolar o salir.</summary>
    public static bool AllowsEnrollmentToken(string method, string path) =>
        IsPost(method) && (Is(path, Enroll) || Is(path, Logout));

    /// <summary>Tokens de cambio de clave o de aviso: solo salir.</summary>
    public static bool IsLogout(string method, string path) => IsPost(method) && Is(path, Logout);

    private static bool IsPost(string method) => HttpMethods.IsPost(method);

    private static bool Is(string path, string route) =>
        string.Equals(path.TrimEnd('/'), route, StringComparison.OrdinalIgnoreCase);
}
