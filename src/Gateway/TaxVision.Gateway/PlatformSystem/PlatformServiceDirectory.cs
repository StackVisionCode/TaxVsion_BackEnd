using Microsoft.Extensions.Options;

namespace TaxVision.Gateway.PlatformSystem;

/// <summary>
/// Los servicios que mira la consola salen de los clusters de YARP (la misma dirección a la que el Gateway ya
/// proxya, en local y en Docker): nombre del cluster → primera dirección. Sin lista aparte que mantener.
/// </summary>
public sealed class PlatformServiceDirectory(IConfiguration configuration, IOptions<PlatformSystemOptions> options)
{
    /// <summary>Todos los clusters (salud).</summary>
    public IReadOnlyDictionary<string, Uri> All() => Read([]);

    /// <summary>Los que tienen la pieza de mensajería de Wolverine (sin los excluidos, p. ej. Communication).</summary>
    public IReadOnlyDictionary<string, Uri> WithMessaging() =>
        Read(options.Value.ExcludedServices.ToHashSet(StringComparer.OrdinalIgnoreCase));

    public Uri? Find(string service) => WithMessaging().TryGetValue(service, out var uri) ? uri : null;

    private Dictionary<string, Uri> Read(HashSet<string> excluded)
    {
        var services = new Dictionary<string, Uri>(StringComparer.OrdinalIgnoreCase);
        foreach (var cluster in configuration.GetSection("ReverseProxy:Clusters").GetChildren())
        {
            var address = cluster.GetSection("Destinations").GetChildren().FirstOrDefault()?["Address"];
            if (excluded.Contains(cluster.Key) || !Uri.TryCreate(address, UriKind.Absolute, out var uri))
                continue;
            services[cluster.Key] = new Uri(uri.ToString().TrimEnd('/') + "/");
        }
        return services.OrderBy(s => s.Key, StringComparer.Ordinal).ToDictionary(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Dirección de Auth (cluster <c>auth</c>), para el token de servicio y los permisos.</summary>
    public Uri AuthAddress()
    {
        var address = configuration
            .GetSection("ReverseProxy:Clusters:auth:Destinations")
            .GetChildren()
            .FirstOrDefault()
            ?["Address"];
        return new Uri((address ?? "http://localhost:5124/").TrimEnd('/') + "/");
    }
}
