namespace TaxVision.Campaigns.Infrastructure.Notifications;

public sealed class NotificationServiceOptions
{
    public const string SectionName = "NotificationService";

    /// <summary>Base URL del servicio Notification. En Docker: http://notification-api:8080.</summary>
    public string BaseUrl { get; set; } = "http://localhost:5320";
}
