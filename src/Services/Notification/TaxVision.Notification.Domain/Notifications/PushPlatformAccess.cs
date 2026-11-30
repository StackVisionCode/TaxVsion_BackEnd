namespace TaxVision.Notification.Domain.Notifications;

/// <summary>Acceso comercial que necesita cada plataforma: Web es el portal; FCM y APNs, la app del cliente.</summary>
public static class PushPlatformAccess
{
    public const string ClientPortal = "access.client_portal";
    public const string ClientMobile = "access.client_mobile";

    public static string KeyFor(PushPlatform platform) => platform == PushPlatform.Web ? ClientPortal : ClientMobile;
}
