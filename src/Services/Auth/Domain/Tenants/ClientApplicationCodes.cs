using BuildingBlocks.ActorTypeAuthorization;

namespace TaxVision.Auth.Domain.Tenants;

/// <summary>Valores internos de cada aplicación (claim <c>app</c>, <c>params</c>) y su clave comercial.</summary>
public static class ClientApplicationCodes
{
    /// <summary>Las aplicaciones del cliente, en el orden en que se informan.</summary>
    public static readonly ClientApplication[] ClientApplications =
    [
        ClientApplication.ClientPortal,
        ClientApplication.ClientMobile,
    ];

    /// <summary>Las tres que se venden con una clave <c>access.*</c>.</summary>
    public static readonly ClientApplication[] Sold =
    [
        ClientApplication.ClientPortal,
        ClientApplication.ClientMobile,
        ClientApplication.CrmMobile,
    ];

    public static string Code(ClientApplication application) =>
        application switch
        {
            ClientApplication.ClientPortal => AccessApplication.ClientPortal,
            ClientApplication.ClientMobile => AccessApplication.ClientMobile,
            ClientApplication.CrmMobile => AccessApplication.CrmMobile,
            ClientApplication.PlatformSupport => AccessApplication.PlatformSupport,
            ClientApplication.PlatformConsole => AccessApplication.PlatformConsole,
            ClientApplication.OfficeAccount => AccessApplication.OfficeAccount,
            _ => AccessApplication.CrmWeb,
        };

    /// <summary>Clave del derecho comercial; null si la aplicación no se vende aparte.</summary>
    public static string? EntitlementKey(ClientApplication application) =>
        application switch
        {
            ClientApplication.ClientPortal => "access.client_portal",
            ClientApplication.ClientMobile => "access.client_mobile",
            ClientApplication.CrmMobile => "access.crm_mobile",
            _ => null,
        };

    public static bool IsSold(ClientApplication application) => EntitlementKey(application) is not null;
}
