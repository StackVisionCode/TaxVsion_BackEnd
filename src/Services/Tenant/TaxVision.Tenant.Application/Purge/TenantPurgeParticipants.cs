namespace TaxVision.Tenant.Application.Purge;

/// <summary>Un servicio que acusa la purga de una oficina. <see cref="Module"/> es el nombre que ve el operador.</summary>
public sealed record TenantPurgeParticipant(string Service, string Module);

/// <summary>
/// V2-F5-L10: servicios cuyo acuse espera la saga de purga. Decisión del dueño (F5): todos los servicios con datos de
/// oficinas. <c>TenantPurgeParticipantsTests</c> lo compara con src/Services (los workers sin base no participan). Las
/// excepciones legales de cada uno están en <c>TenantPurgeLegalExceptions</c>.
/// </summary>
public static class TenantPurgeParticipants
{
    public static IReadOnlyList<TenantPurgeParticipant> All { get; } =
    [
        new("Auth", "Users and sign-in"),
        new("Billing", "Billing"),
        new("Calendar", "Calendar"),
        new("Campaigns", "Campaigns"),
        new("Catalog", "Catalog"),
        new("CloudStorage", "Files and cloud storage"),
        new("Communication", "Chat and meetings"),
        new("Connectors", "Mailboxes"),
        new("Correspondence", "Email"),
        new("Customer", "Clients"),
        new("Documents", "Documents"),
        new("FinancialInsights", "Financial Insights"),
        new("Growth", "Referrals"),
        new("Inventory", "Inventory"),
        new("Mobile", "Mobile"),
        new("Notes", "Notes"),
        new("Notification", "Notifications"),
        new("PaymentApp", "Subscription payments"),
        new("PaymentClient", "Client payments"),
        new("Postmaster", "Email delivery"),
        new("Reminder", "Reminders"),
        new("Scribe", "Email templates"),
        new("Signature", "E-signatures"),
        new("Sms", "Text messages"),
        new("Subscription", "Subscription"),
        new("Tasks", "Tasks and client forms"),
        new("Tenant", "Office settings"),
        new("Wallet", "Wallet"),
    ];

    public static IReadOnlyList<string> Services { get; } = All.Select(p => p.Service).ToArray();

    /// <summary>Nombre visible del servicio, o el propio servicio si no está registrado.</summary>
    public static string ModuleOf(string service) =>
        All.FirstOrDefault(p => string.Equals(p.Service, service, StringComparison.Ordinal))?.Module ?? service;
}
