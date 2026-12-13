namespace TaxVision.Gateway.Middleware;

/// <summary>
/// SP-10: fuera de desarrollo se quitan los orígenes de servidores de desarrollo (localhost o 127.0.0.1
/// con puerto). Los de las apps móviles (http/https://localhost sin puerto, capacitor://, ionic://) siguen.
/// </summary>
public static class CorsOriginPolicy
{
    public static string[] ForEnvironment(IEnumerable<string> configured, bool isDevelopment) =>
        isDevelopment ? [.. configured] : [.. configured.Where(origin => !IsDevServer(origin))];

    private static bool IsDevServer(string origin)
    {
        if (!Uri.TryCreate(origin.Trim(), UriKind.Absolute, out var uri))
            return false;
        var web = uri.Scheme is "http" or "https";
        return web && uri.IsLoopback && !uri.IsDefaultPort;
    }
}
