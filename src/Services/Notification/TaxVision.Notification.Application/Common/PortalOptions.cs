namespace TaxVision.Notification.Application.Common;

/// <summary>URLs públicas del frontend para construir enlaces en los correos.</summary>
public sealed class PortalOptions
{
    public const string SectionName = "Portal";

    /// <summary>Base del CRM (personal de la oficina), p. ej. https://app.taxoffix.io. Los correos
    /// de usuarios de tenant (invitación, reset, etc.) linkean acá.</summary>
    public string BaseUrl { get; set; } = "http://localhost:4200";

    /// <summary>Base del PORTAL DEL CLIENTE, p. ej. https://client.taxoffix.io. Los correos del
    /// cliente (pedidos de documentación, doc rechazado) DEBEN linkear acá, NO al CRM — el cliente es
    /// CustomerPortal y no puede entrar a app. Config real por ambiente.
    /// Solo se usa como FALLBACK: con el host del tenant resuelto, el link va a
    /// <c>https://{host}{ClientPathPrefix}</c> (ver <see cref="TenantEmailLinks"/>).</summary>
    public string ClientBaseUrl { get; set; } = "http://localhost:4200";

    /// <summary>Prefijo de ruta del PORTAL DEL CLIENTE dentro del subdominio del tenant, p. ej.
    /// "/portal". Los correos al cliente apuntan a <c>https://{host}{ClientPathPrefix}</c>.</summary>
    public string ClientPathPrefix { get; set; } = "/portal";

    /// <summary>URL fija de la consola, solo para local (p. ej. http://localhost:4400). Vacía, la consola es
    /// <c>https://admin.{dominio}</c> con el dominio de la plataforma guardado en base.</summary>
    public string PlatformConsoleBaseUrl { get; set; } = "";

    /// <summary>Base de los enlaces a la consola: la URL fija si hay, si no la del dominio de la plataforma.</summary>
    public string ConsoleBase(BuildingBlocks.Platform.IPlatformSettings platform) =>
        string.IsNullOrWhiteSpace(PlatformConsoleBaseUrl)
            ? $"https://{platform.Current.ConsoleHost}"
            : PlatformConsoleBaseUrl.TrimEnd('/');

    /// <summary>Solo local: base del CRM (p. ej. http://localhost:4200) en lugar del subdominio de la oficina.
    /// Vacía en producción.</summary>
    public string LocalStaffBaseUrl { get; set; } = "";

    /// <summary>Solo local: base del portal del cliente (p. ej. http://localhost:4300), sin prefijo. Vacía en
    /// producción.</summary>
    public string LocalClientBaseUrl { get; set; } = "";

    // El dominio de las oficinas y el nombre de la plataforma no viven acá: salen de IPlatformSettings
    // (Tenant), así que un cambio de marca o dominio no exige tocar esta config.
}
