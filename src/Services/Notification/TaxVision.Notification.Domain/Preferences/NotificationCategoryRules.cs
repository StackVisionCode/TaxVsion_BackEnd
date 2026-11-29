using TaxVision.Notification.Domain.Notifications;

namespace TaxVision.Notification.Domain.Preferences;

/// <summary>
/// La categoría "Cuenta y seguridad" nunca se puede apagar (protege al propio usuario y a la
/// plataforma) — se muestra en la pantalla de preferencias con el interruptor deshabilitado,
/// no se oculta, mismo criterio que <c>TermsAcceptance</c> en Auth.
/// </summary>
public static class NotificationCategoryRules
{
    public static bool IsLocked(NotificationCategory category) => category == NotificationCategory.AccountSecurity;

    /// <summary>Categorías de las campañas de la oficina: las ve y las cambia el cliente, no el personal.</summary>
    public static bool IsCustomerManaged(NotificationCategory category) =>
        category is NotificationCategory.OfficeUpdates or NotificationCategory.Promotions;

    /// <summary>
    /// Valor de un interruptor que el usuario no tocó. Todo está encendido salvo el Push de promociones, que es
    /// opt-in: solo llega a quien lo activó.
    /// </summary>
    public static bool DefaultEnabled(NotificationCategory category, NotificationChannel channel) =>
        !(category == NotificationCategory.Promotions && channel == NotificationChannel.Push);
}
