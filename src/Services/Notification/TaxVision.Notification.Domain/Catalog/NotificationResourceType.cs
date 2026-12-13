namespace TaxVision.Notification.Domain.Catalog;

public enum NotificationResourceType
{
    Task,
    Reminder,
    ClientRequest,
    EmailThread,
    SignatureRequest,
    Meeting,
    Appointment,
    Conversation,
    Recording,
    CustomerDocuments,
    File,
    StorageSettings,
    Billing,
    Invoice,
    MailboxSettings,
    SecuritySettings,
    ImportJob,
    SupportTicket,
    Seats,
    Document,
    FormRequest,
    ComplianceSettings,
    Campaign,
    UserManagement,
    Referral,
    FinancialImportBatch,
    Wallet,
    WalletSettings,
    TaskSeries,

    /// <summary>PB-14: lista de clientes archivados sin actividad.</summary>
    ArchivedClientsReview,

    /// <summary>F1-10 (PC-03): pantalla "TaxOffix access" de la oficina.</summary>
    TaxOffixAccess,
}
