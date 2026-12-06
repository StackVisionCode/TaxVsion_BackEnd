namespace TaxVision.Gateway.PlatformSystem;

/// <summary>V2-F8-L03: sección <c>Gateway:PlatformSystem</c>.</summary>
public sealed class PlatformSystemOptions
{
    public const string SectionName = "Gateway:PlatformSystem";

    /// <summary>Credenciales M2M del Gateway (cliente de Auth). Sin ellas no hay estado de mensajería ni permisos.</summary>
    public string ClientId { get; set; } = string.Empty;

    public string ClientSecret { get; set; } = string.Empty;

    /// <summary>Clusters de YARP que no son servicios .NET con la pieza (Communication es Node).</summary>
    public string[] ExcludedServices { get; set; } = ["communication"];

    /// <summary>Tope de cada llamada a un servicio: uno lento no frena la respuesta.</summary>
    public int ServiceTimeoutSeconds { get; set; } = 4;

    /// <summary>Caché corta de los permisos del operador que responde Auth.</summary>
    public int PermissionCacheSeconds { get; set; } = 60;

    /// <summary>Antigüedad máxima de la reautenticación para reintentar o descartar.</summary>
    public int ReauthenticationMinutes { get; set; } = 10;
}
