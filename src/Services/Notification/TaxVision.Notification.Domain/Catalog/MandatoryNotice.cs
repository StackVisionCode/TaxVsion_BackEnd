using TaxVision.Notification.Domain.Notifications;
using TaxVision.Notification.Domain.Preferences;

namespace TaxVision.Notification.Domain.Catalog;

/// <summary>Un aviso que no se puede apagar y los canales por los que llega siempre.</summary>
public sealed record MandatoryNotice(
    string Kind,
    NotificationCategory Category,
    IReadOnlyList<NotificationChannel> Channels
);
