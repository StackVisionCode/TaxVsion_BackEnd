using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Domain.Notifications;
using TaxVision.Notification.Domain.Preferences;

namespace TaxVision.Notification.Application.Campaigns.Reachability;

/// <summary>
/// Mismo orden de decisión que los ejecutores de Push e In-App, para que la vista previa diga lo que hará el envío.
/// Sin propósito (campaña anterior) cuenta como promoción.
/// </summary>
public static class CampaignReachabilityRules
{
    public const string NoPortalAccount = "no_portal_account";
    public const string UserInactive = "user_inactive";
    public const string NoDevice = "no_device";
    public const string AppAccessUnavailable = "app_access_unavailable";

    public static NotificationCategory CategoryOf(string? purpose) =>
        string.Equals(purpose, "OfficeUpdate", StringComparison.OrdinalIgnoreCase)
            ? NotificationCategory.OfficeUpdates
            : NotificationCategory.Promotions;

    public static CustomerReachability Evaluate(
        Guid customerId,
        PortalReachabilityFacts? facts,
        NotificationCategory category,
        OfficeAppAccess access
    ) =>
        facts is null
            ? new(customerId, ChannelReachability.No(NoPortalAccount), ChannelReachability.No(NoPortalAccount))
            : new(customerId, Push(facts, category, access), InApp(facts, category, access));

    // Push: usuario activo, preferencia y un dispositivo fresco de una aplicación con acceso.
    private static ChannelReachability Push(
        PortalReachabilityFacts facts,
        NotificationCategory category,
        OfficeAppAccess access
    )
    {
        if (CommonReason(facts, access) is { } reason)
            return ChannelReachability.No(reason);
        if (!IsOn(facts.PushPreference, category, NotificationChannel.Push))
            return ChannelReachability.No(PreferenceOff(category, NotificationChannel.Push));
        var usableDevices =
            (access.Portal ? facts.FreshWebDevices : 0) + (access.Mobile ? facts.FreshMobileDevices : 0);
        return usableDevices > 0 ? ChannelReachability.Yes : ChannelReachability.No(NoDevice);
    }

    // In-App: basta con acceso al portal o a la app, usuario activo y preferencia.
    private static ChannelReachability InApp(
        PortalReachabilityFacts facts,
        NotificationCategory category,
        OfficeAppAccess access
    )
    {
        if (CommonReason(facts, access) is { } reason)
            return ChannelReachability.No(reason);
        return IsOn(facts.InAppPreference, category, NotificationChannel.InApp)
            ? ChannelReachability.Yes
            : ChannelReachability.No(PreferenceOff(category, NotificationChannel.InApp));
    }

    private static string? CommonReason(PortalReachabilityFacts facts, OfficeAppAccess access) =>
        !access.Any ? AppAccessUnavailable
        : facts.UserInactive ? UserInactive
        : null;

    private static bool IsOn(bool? stored, NotificationCategory category, NotificationChannel channel) =>
        stored ?? NotificationCategoryRules.DefaultEnabled(category, channel);

    private static string PreferenceOff(NotificationCategory category, NotificationChannel channel) =>
        (category, channel) switch
        {
            (NotificationCategory.OfficeUpdates, NotificationChannel.Push) => "office_updates_push_off",
            (NotificationCategory.OfficeUpdates, _) => "office_updates_inapp_off",
            (_, NotificationChannel.Push) => "promotions_push_off",
            _ => "promotions_inapp_off",
        };
}
