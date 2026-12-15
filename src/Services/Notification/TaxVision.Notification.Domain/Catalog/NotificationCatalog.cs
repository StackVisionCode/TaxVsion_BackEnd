using System.Collections.Frozen;
using TaxVision.Notification.Domain.Notifications;
using TaxVision.Notification.Domain.Preferences;

namespace TaxVision.Notification.Domain.Catalog;

public static class NotificationCatalog
{
    private static readonly IReadOnlySet<NotificationChannel> InApp = Channels(NotificationChannel.InApp);
    private static readonly IReadOnlySet<NotificationChannel> Email = Channels(NotificationChannel.Email);
    private static readonly IReadOnlySet<NotificationChannel> InAppEmail = Channels(
        NotificationChannel.InApp,
        NotificationChannel.Email
    );
    private static readonly IReadOnlySet<NotificationChannel> InAppEmailPush = Channels(
        NotificationChannel.InApp,
        NotificationChannel.Email,
        NotificationChannel.Push
    );
    private static readonly IReadOnlySet<NotificationChannel> InAppPush = Channels(
        NotificationChannel.InApp,
        NotificationChannel.Push
    );
    private static readonly IReadOnlySet<NotificationChannel> Transactional = Channels(
        NotificationChannel.InApp,
        NotificationChannel.Email,
        NotificationChannel.Sms
    );

    private static readonly FrozenDictionary<string, NotificationCatalogEntry> Entries = new[]
    {
        Entry(
            // V2-F2-L08: aviso a la oficina cuando un operador abre la vista previa de un archivo en moderación.
            NotificationKinds.CloudStorageModerationPreviewAccessed,
            NotificationCatalogCategory.DocumentsStorage,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.ByPermission,
            InApp,
            false,
            "file",
            NotificationAction.Open
        ),
        Entry(
            NotificationKinds.CloudStorageFileBlockedByPolicy,
            NotificationCatalogCategory.DocumentsStorage,
            NotificationPriority.High,
            // ByPermission: owner (TenantOwnerAudience) + suscriptores con `notifications.storage.alerts`,
            // mismo patron que FileInfected/StorageLimitExceeded — ver C16-b.
            NotificationRecipientPolicy.ByPermission,
            InApp,
            false,
            "file",
            NotificationAction.Review
        ),
        Entry(
            // T-20: solo a quien subió el archivo; el motivo con la puntuación no se muestra.
            NotificationKinds.CloudStorageFilePendingReview,
            NotificationCatalogCategory.DocumentsStorage,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.ExplicitUser,
            InApp,
            false,
            "file",
            NotificationAction.Review
        ),
        Entry(
            NotificationKinds.CloudStorageFileInfected,
            NotificationCatalogCategory.DocumentsStorage,
            NotificationPriority.Urgent,
            NotificationRecipientPolicy.ByPermission,
            InAppEmailPush,
            true,
            "file",
            NotificationAction.Review,
            // El push nunca es obligatorio.
            InAppEmail
        ),
        Entry(
            NotificationKinds.CloudStorageStorageLimitExceeded,
            NotificationCatalogCategory.DocumentsStorage,
            NotificationPriority.High,
            NotificationRecipientPolicy.ByPermission,
            InAppPush,
            false,
            "storage_settings",
            NotificationAction.Open
        ),
        Entry(
            // Uso del almacenamiento: 80, 95 y 100 %. Solo los dos últimos salen de la app.
            NotificationKinds.CloudStorageRunningLow,
            NotificationCatalogCategory.DocumentsStorage,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.ByPermission,
            InApp,
            false,
            "storage_settings",
            NotificationAction.Open
        ),
        Entry(
            // 95 %: pronto dejarán de entrar archivos.
            NotificationKinds.CloudStorageAlmostFull,
            NotificationCatalogCategory.DocumentsStorage,
            NotificationPriority.High,
            NotificationRecipientPolicy.ByPermission,
            InAppEmailPush,
            false,
            "storage_settings",
            NotificationAction.Open
        ),
        Entry(
            // Lleno: no entra nada nuevo.
            NotificationKinds.CloudStorageFull,
            NotificationCatalogCategory.DocumentsStorage,
            NotificationPriority.Urgent,
            NotificationRecipientPolicy.ByPermission,
            InAppEmailPush,
            false,
            "storage_settings",
            NotificationAction.Open
        ),
        Entry(
            // Firmas, facturas o grabaciones que no cupieron y esperan espacio.
            NotificationKinds.CloudStorageFilesWaiting,
            NotificationCatalogCategory.DocumentsStorage,
            NotificationPriority.High,
            NotificationRecipientPolicy.ByPermission,
            InAppEmail,
            false,
            "storage_settings",
            NotificationAction.Open
        ),
        Entry(
            // Todo lo que esperaba espacio ya se guardó.
            NotificationKinds.CloudStorageWaitingFilesSaved,
            NotificationCatalogCategory.DocumentsStorage,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.ByPermission,
            InApp,
            false,
            "storage_settings",
            NotificationAction.Open
        ),
        Entry(
            // Grabaciones en espera que se borrarán pronto.
            NotificationKinds.CloudStorageRecordingsExpiring,
            NotificationCatalogCategory.DocumentsStorage,
            NotificationPriority.High,
            NotificationRecipientPolicy.ByPermission,
            InAppEmail,
            false,
            "storage_settings",
            NotificationAction.Open
        ),
        Entry(
            NotificationKinds.CloudStorageFolderItemAdded,
            NotificationCatalogCategory.DocumentsStorage,
            NotificationPriority.High,
            NotificationRecipientPolicy.ExplicitUser,
            InApp,
            false,
            "file",
            NotificationAction.Review
        ),
        Entry(
            NotificationKinds.CloudStorageDmcaTakedown,
            NotificationCatalogCategory.DocumentsStorage,
            NotificationPriority.Urgent,
            NotificationRecipientPolicy.ByPermission,
            InAppEmail,
            true,
            "file",
            NotificationAction.Review
        ),
        Entry(
            NotificationKinds.CloudStorageDmcaReinstated,
            NotificationCatalogCategory.DocumentsStorage,
            NotificationPriority.High,
            NotificationRecipientPolicy.ByPermission,
            InAppEmail,
            true,
            "file",
            NotificationAction.Open
        ),
        Entry(
            NotificationKinds.CloudStorageLegalHoldPlaced,
            NotificationCatalogCategory.DocumentsStorage,
            NotificationPriority.Urgent,
            NotificationRecipientPolicy.ByPermission,
            InAppEmail,
            true,
            "file",
            NotificationAction.Review
        ),
        Entry(
            NotificationKinds.CloudStorageLegalHoldLifted,
            NotificationCatalogCategory.DocumentsStorage,
            NotificationPriority.High,
            NotificationRecipientPolicy.ByPermission,
            InAppEmail,
            true,
            "file",
            NotificationAction.Open
        ),
        Entry(
            NotificationKinds.CloudStorageDmcaCounterNoticeSubmitted,
            NotificationCatalogCategory.DocumentsStorage,
            NotificationPriority.High,
            NotificationRecipientPolicy.ByPermission,
            InAppEmail,
            true,
            "file",
            NotificationAction.Review
        ),
        Entry(
            NotificationKinds.CloudStorageCustomerDocumentUploaded,
            NotificationCatalogCategory.Clients,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.ExplicitUser,
            InApp,
            false,
            "customer_documents",
            NotificationAction.Review
        ),
        Entry(
            NotificationKinds.SignatureSignerInvited,
            NotificationCatalogCategory.Portal,
            NotificationPriority.High,
            NotificationRecipientPolicy.CustomerPortal,
            Transactional,
            true,
            "signature_request",
            NotificationAction.Sign
        ),
        Entry(
            NotificationKinds.SignatureDocumentSigned,
            NotificationCatalogCategory.Signatures,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.ExplicitUser,
            InApp,
            false,
            "signature_request",
            NotificationAction.Open
        ),
        Entry(
            // Solo Node: a la cuenta del portal del cliente que firmó.
            NotificationKinds.SignatureDocumentSignedCustomerSigner,
            NotificationCatalogCategory.Signatures,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.CustomerPortal,
            InApp,
            false,
            "signature_request",
            NotificationAction.Open
        ),
        Entry(
            NotificationKinds.SignatureRequestCompleted,
            NotificationCatalogCategory.Signatures,
            NotificationPriority.High,
            NotificationRecipientPolicy.ExplicitUser,
            InAppEmail,
            false,
            "signature_request",
            NotificationAction.Open
        ),
        Entry(
            NotificationKinds.SignatureSignerRejected,
            NotificationCatalogCategory.Signatures,
            NotificationPriority.High,
            NotificationRecipientPolicy.ExplicitUser,
            InAppEmail,
            false,
            "signature_request",
            NotificationAction.Review
        ),
        Entry(
            NotificationKinds.SignatureRequestExpired,
            NotificationCatalogCategory.Signatures,
            NotificationPriority.High,
            NotificationRecipientPolicy.ExplicitUser,
            InAppEmail,
            false,
            "signature_request",
            NotificationAction.Open
        ),
        Entry(
            NotificationKinds.SignatureSignerVerificationFailed,
            NotificationCatalogCategory.Security,
            NotificationPriority.High,
            NotificationRecipientPolicy.ExplicitUser,
            InApp,
            true,
            "signature_request",
            NotificationAction.Review
        ),
        Entry(
            NotificationKinds.SignatureSignerLockedOut,
            NotificationCatalogCategory.Security,
            NotificationPriority.High,
            NotificationRecipientPolicy.ByPermission,
            InApp,
            false,
            "signature_request",
            NotificationAction.Review
        ),
        Entry(
            NotificationKinds.SignatureSignerPinFailed,
            NotificationCatalogCategory.Security,
            NotificationPriority.High,
            NotificationRecipientPolicy.ExplicitUser,
            InApp,
            true,
            "signature_request",
            NotificationAction.Review
        ),
        Entry(
            NotificationKinds.SignatureRequestSealingFailed,
            NotificationCatalogCategory.Signatures,
            NotificationPriority.Urgent,
            NotificationRecipientPolicy.ExplicitUser,
            InApp,
            false,
            "signature_request",
            NotificationAction.Review
        ),
        Entry(
            NotificationKinds.SignatureRequestCanceledByAnother,
            NotificationCatalogCategory.Signatures,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.ExplicitUser,
            InApp,
            false,
            "signature_request",
            NotificationAction.Open
        ),
        Entry(
            NotificationKinds.CustomerBulkImported,
            NotificationCatalogCategory.Clients,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.ExplicitUser,
            InApp,
            false,
            "import_job",
            NotificationAction.Open,
            preferenceCategory: NotificationCategory.Collaboration
        ),
        Entry(
            NotificationKinds.CustomerImportFailed,
            NotificationCatalogCategory.Clients,
            NotificationPriority.High,
            NotificationRecipientPolicy.ExplicitUser,
            InApp,
            false,
            "import_job",
            NotificationAction.Review,
            preferenceCategory: NotificationCategory.Collaboration
        ),
        Entry(
            NotificationKinds.ConnectorsOAuthRefreshFailed,
            NotificationCatalogCategory.Work,
            NotificationPriority.High,
            NotificationRecipientPolicy.MailboxAudience,
            InApp,
            false,
            "mailbox_settings",
            NotificationAction.Reconnect
        ),
        Entry(
            NotificationKinds.ConnectorsWatchExpired,
            NotificationCatalogCategory.Work,
            NotificationPriority.High,
            NotificationRecipientPolicy.MailboxAudience,
            InApp,
            false,
            "mailbox_settings",
            NotificationAction.Reconnect
        ),
        Entry(
            NotificationKinds.CorrespondenceCustomerEmailReceived,
            NotificationCatalogCategory.Work,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.MailboxAudience,
            InApp,
            false,
            "email_thread",
            NotificationAction.Open
        ),
        // Correo enviado desde el CRM que no se entregó: solo a quien lo envió.
        Entry(
            NotificationKinds.CorrespondenceDeliveryFailed,
            NotificationCatalogCategory.Work,
            NotificationPriority.High,
            NotificationRecipientPolicy.ExplicitUser,
            InApp,
            false,
            "email_thread",
            NotificationAction.Open
        ),
        Entry(
            NotificationKinds.TasksTaskAssigned,
            NotificationCatalogCategory.Work,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.ExplicitUser,
            InApp,
            false,
            "task",
            NotificationAction.Open
        ),
        Entry(
            NotificationKinds.TasksTaskUnblocked,
            NotificationCatalogCategory.Work,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.ExplicitUser,
            InApp,
            false,
            "task",
            NotificationAction.Open
        ),
        Entry(
            NotificationKinds.TasksTaskDueChanged,
            NotificationCatalogCategory.Work,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.ExplicitUser,
            InApp,
            false,
            "task",
            NotificationAction.Open
        ),
        Entry(
            NotificationKinds.TasksSeriesEnded,
            NotificationCatalogCategory.Work,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.ExplicitUser,
            InApp,
            false,
            "task_series",
            NotificationAction.Open
        ),
        Entry(
            NotificationKinds.TasksTaskOverdue,
            NotificationCatalogCategory.Work,
            NotificationPriority.High,
            NotificationRecipientPolicy.ExplicitUser,
            InAppPush,
            false,
            "task",
            NotificationAction.Open
        ),
        Entry(
            NotificationKinds.TasksAttachmentRejected,
            NotificationCatalogCategory.Work,
            NotificationPriority.High,
            NotificationRecipientPolicy.ExplicitUser,
            InAppPush,
            false,
            "task",
            NotificationAction.Review,
            preferenceCategory: NotificationCategory.DocumentsAndSignatures
        ),
        Entry(
            NotificationKinds.TasksClientRequestCreated,
            NotificationCatalogCategory.Portal,
            NotificationPriority.High,
            NotificationRecipientPolicy.CustomerPortal,
            InAppEmail,
            true,
            "client_request",
            NotificationAction.Open
        ),
        Entry(
            NotificationKinds.TasksClientRequestFulfilled,
            NotificationCatalogCategory.Work,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.ExplicitUser,
            InAppPush,
            false,
            "client_request",
            NotificationAction.Review,
            preferenceCategory: NotificationCategory.DocumentsAndSignatures
        ),
        Entry(
            NotificationKinds.TasksClientRequestDocumentRejected,
            NotificationCatalogCategory.Portal,
            NotificationPriority.High,
            NotificationRecipientPolicy.Participants,
            InAppEmail,
            true,
            "client_request",
            NotificationAction.Review
        ),
        Entry(
            NotificationKinds.TasksWaitingOnClient,
            NotificationCatalogCategory.Portal,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.CustomerPortal,
            InAppEmail,
            true,
            "task",
            NotificationAction.Open
        ),
        Entry(
            NotificationKinds.TasksFormRequestAssigned,
            NotificationCatalogCategory.Portal,
            NotificationPriority.High,
            NotificationRecipientPolicy.CustomerPortal,
            InAppEmailPush,
            true,
            "form_request",
            NotificationAction.Open,
            InAppEmail,
            preferenceCategory: NotificationCategory.ClientRequests
        ),
        Entry(
            NotificationKinds.TasksFormRequestSubmitted,
            NotificationCatalogCategory.Work,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.Participants,
            InAppEmailPush,
            false,
            "form_request",
            NotificationAction.Review,
            preferenceCategory: NotificationCategory.ClientRequests
        ),
        Entry(
            NotificationKinds.TasksFormRequestReturned,
            NotificationCatalogCategory.Portal,
            NotificationPriority.High,
            NotificationRecipientPolicy.CustomerPortal,
            InAppEmailPush,
            true,
            "form_request",
            NotificationAction.Open,
            InAppEmail,
            preferenceCategory: NotificationCategory.ClientRequests
        ),
        Entry(
            NotificationKinds.TasksFormRequestCompleted,
            NotificationCatalogCategory.Portal,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.CustomerPortal,
            InAppEmailPush,
            false,
            "form_request",
            NotificationAction.Open,
            preferenceCategory: NotificationCategory.ClientRequests
        ),
        Entry(
            NotificationKinds.TasksFormRequestCancelled,
            NotificationCatalogCategory.Portal,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.CustomerPortal,
            InApp,
            false,
            "form_request",
            NotificationAction.Open,
            preferenceCategory: NotificationCategory.ClientRequests
        ),
        Entry(
            NotificationKinds.TasksFormAttachmentRejected,
            NotificationCatalogCategory.Portal,
            NotificationPriority.High,
            NotificationRecipientPolicy.CustomerPortal,
            InAppEmailPush,
            true,
            "form_request",
            NotificationAction.Open,
            InAppEmail,
            preferenceCategory: NotificationCategory.ClientRequests
        ),
        Entry(
            NotificationKinds.TasksFormAttachmentRejectedStaff,
            NotificationCatalogCategory.Work,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.ExplicitUser,
            InApp,
            false,
            "form_request",
            NotificationAction.Review,
            preferenceCategory: NotificationCategory.ClientRequests
        ),
        Entry(
            NotificationKinds.TasksFormRequestReminder,
            NotificationCatalogCategory.Portal,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.CustomerPortal,
            InAppEmailPush,
            false,
            "form_request",
            NotificationAction.Open,
            preferenceCategory: NotificationCategory.ClientRequests
        ),
        Entry(
            NotificationKinds.TasksFormAccessLink,
            NotificationCatalogCategory.Portal,
            NotificationPriority.High,
            NotificationRecipientPolicy.ExplicitUser,
            Email,
            true,
            "form_request",
            NotificationAction.Open,
            preferenceCategory: NotificationCategory.ClientRequests
        ),
        Entry(
            NotificationKinds.TasksFormAccessCode,
            NotificationCatalogCategory.Security,
            NotificationPriority.High,
            NotificationRecipientPolicy.ExplicitUser,
            Email,
            true,
            "form_request",
            NotificationAction.Open,
            preferenceCategory: NotificationCategory.ClientRequests
        ),
        Entry(
            NotificationKinds.TasksFormActionFailed,
            NotificationCatalogCategory.Work,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.ExplicitUser,
            InAppEmailPush,
            false,
            "form_request",
            NotificationAction.Review,
            preferenceCategory: NotificationCategory.ClientRequests
        ),
        Entry(
            NotificationKinds.TasksFormParticipantReturned,
            NotificationCatalogCategory.Portal,
            NotificationPriority.High,
            NotificationRecipientPolicy.ExplicitUser,
            Email,
            true,
            "form_request",
            NotificationAction.Open,
            preferenceCategory: NotificationCategory.ClientRequests
        ),
        Entry(
            NotificationKinds.TasksFormParticipantReminder,
            NotificationCatalogCategory.Portal,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.ExplicitUser,
            Email,
            true,
            "form_request",
            NotificationAction.Open,
            preferenceCategory: NotificationCategory.ClientRequests
        ),
        Entry(
            NotificationKinds.TasksFormParticipantCompleted,
            NotificationCatalogCategory.Portal,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.ExplicitUser,
            Email,
            true,
            "form_request",
            NotificationAction.Open,
            preferenceCategory: NotificationCategory.ClientRequests
        ),
        Entry(
            NotificationKinds.TasksFormParticipantCancelled,
            NotificationCatalogCategory.Portal,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.ExplicitUser,
            Email,
            true,
            "form_request",
            NotificationAction.Open,
            preferenceCategory: NotificationCategory.ClientRequests
        ),
        Entry(
            NotificationKinds.TasksFormParticipantAttachmentRejected,
            NotificationCatalogCategory.Portal,
            NotificationPriority.High,
            NotificationRecipientPolicy.ExplicitUser,
            Email,
            true,
            "form_request",
            NotificationAction.Open,
            preferenceCategory: NotificationCategory.ClientRequests
        ),
        Entry(
            NotificationKinds.RemindersDue,
            NotificationCatalogCategory.Work,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.ExplicitUser,
            InAppEmailPush,
            false,
            "reminder",
            NotificationAction.Open,
            preferenceCategory: NotificationCategory.Reminders
        ),
        Entry(
            NotificationKinds.CalendarAppointmentScheduled,
            NotificationCatalogCategory.CalendarMeetings,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.Participants,
            InAppEmailPush,
            false,
            "appointment",
            NotificationAction.Open
        ),
        Entry(
            NotificationKinds.CalendarAttendeeAdded,
            NotificationCatalogCategory.CalendarMeetings,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.Participants,
            InAppEmailPush,
            false,
            "appointment",
            NotificationAction.Open
        ),
        Entry(
            NotificationKinds.CalendarBookingRequested,
            NotificationCatalogCategory.CalendarMeetings,
            NotificationPriority.High,
            NotificationRecipientPolicy.ExplicitUser,
            InAppPush,
            false,
            "appointment",
            NotificationAction.Open
        ),
        Entry(
            NotificationKinds.CalendarBookingConfirmed,
            NotificationCatalogCategory.CalendarMeetings,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.CustomerPortal,
            InApp,
            false,
            "appointment",
            NotificationAction.Open
        ),
        Entry(
            NotificationKinds.CalendarBookingDeclined,
            NotificationCatalogCategory.CalendarMeetings,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.Participants,
            InAppEmail,
            false,
            "appointment",
            NotificationAction.Open
        ),
        Entry(
            NotificationKinds.CalendarAppointmentBookedOnline,
            NotificationCatalogCategory.CalendarMeetings,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.Participants,
            InAppPush,
            false,
            "appointment",
            NotificationAction.Open
        ),
        Entry(
            NotificationKinds.CalendarAppointmentUpdated,
            NotificationCatalogCategory.CalendarMeetings,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.Participants,
            InAppEmailPush,
            false,
            "appointment",
            NotificationAction.Open
        ),
        Entry(
            NotificationKinds.CalendarAppointmentRescheduled,
            NotificationCatalogCategory.CalendarMeetings,
            NotificationPriority.High,
            NotificationRecipientPolicy.Participants,
            InAppEmailPush,
            false,
            "appointment",
            NotificationAction.Open
        ),
        Entry(
            NotificationKinds.CalendarAppointmentCancelled,
            NotificationCatalogCategory.CalendarMeetings,
            NotificationPriority.High,
            NotificationRecipientPolicy.Participants,
            InAppEmailPush,
            false,
            "appointment",
            NotificationAction.Open
        ),
        Entry(
            NotificationKinds.CalendarAttendeeResponded,
            NotificationCatalogCategory.CalendarMeetings,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.ExplicitUser,
            InApp,
            false,
            "appointment",
            NotificationAction.Open
        ),
        Entry(
            NotificationKinds.CalendarAppointmentStartingSoon,
            NotificationCatalogCategory.CalendarMeetings,
            NotificationPriority.High,
            NotificationRecipientPolicy.Participants,
            InAppPush,
            false,
            "appointment",
            NotificationAction.Open
        ),
        Entry(
            NotificationKinds.CommunicationMeetingInvitationCreated,
            NotificationCatalogCategory.CalendarMeetings,
            NotificationPriority.High,
            NotificationRecipientPolicy.ExplicitUser,
            InAppEmail,
            false,
            "meeting",
            NotificationAction.Open
        ),
        Entry(
            NotificationKinds.CommunicationMeetingInvitationRevoked,
            NotificationCatalogCategory.CalendarMeetings,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.ExplicitUser,
            InApp,
            false,
            "meeting",
            NotificationAction.Review
        ),
        Entry(
            NotificationKinds.CommunicationMeetingCancelled,
            NotificationCatalogCategory.CalendarMeetings,
            NotificationPriority.High,
            NotificationRecipientPolicy.Participants,
            InAppEmail,
            false,
            "meeting",
            NotificationAction.Review
        ),
        Entry(
            NotificationKinds.CommunicationMeetingRescheduled,
            NotificationCatalogCategory.CalendarMeetings,
            NotificationPriority.High,
            NotificationRecipientPolicy.Participants,
            InAppEmail,
            false,
            "meeting",
            NotificationAction.Open
        ),
        Entry(
            NotificationKinds.CommunicationMeetingReminder,
            NotificationCatalogCategory.CalendarMeetings,
            NotificationPriority.High,
            NotificationRecipientPolicy.Participants,
            InAppEmail,
            false,
            "meeting",
            NotificationAction.Open
        ),
        Entry(
            NotificationKinds.CommunicationChatMessagesMissed,
            NotificationCatalogCategory.Work,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.ExplicitUser,
            InApp,
            false,
            "conversation",
            NotificationAction.Open
        ),
        Entry(
            // Solo Node: al usuario que agregaron a un grupo.
            NotificationKinds.CommunicationChatGroupMemberAdded,
            NotificationCatalogCategory.Work,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.ExplicitUser,
            InApp,
            false,
            "conversation",
            NotificationAction.Open
        ),
        Entry(
            NotificationKinds.CommunicationCallMissed,
            NotificationCatalogCategory.CalendarMeetings,
            NotificationPriority.High,
            NotificationRecipientPolicy.ExplicitUser,
            InApp,
            false,
            "conversation",
            NotificationAction.Open,
            preferenceCategory: NotificationCategory.Collaboration
        ),
        Entry(
            NotificationKinds.CommunicationCallRecordingReady,
            NotificationCatalogCategory.CalendarMeetings,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.Participants,
            InApp,
            false,
            "recording",
            NotificationAction.Open,
            preferenceCategory: NotificationCategory.Collaboration
        ),
        Entry(
            NotificationKinds.CommunicationCallRecordingFailed,
            NotificationCatalogCategory.CalendarMeetings,
            NotificationPriority.High,
            NotificationRecipientPolicy.Participants,
            InApp,
            false,
            "recording",
            NotificationAction.Review,
            preferenceCategory: NotificationCategory.Collaboration
        ),
        Entry(
            NotificationKinds.CommunicationMeetingRecordingReady,
            NotificationCatalogCategory.CalendarMeetings,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.ExplicitUser,
            InAppEmailPush,
            false,
            "recording",
            NotificationAction.Open,
            preferenceCategory: NotificationCategory.Collaboration
        ),
        Entry(
            NotificationKinds.CommunicationMeetingRecordingFailed,
            NotificationCatalogCategory.CalendarMeetings,
            NotificationPriority.High,
            NotificationRecipientPolicy.ExplicitUser,
            InApp,
            false,
            "recording",
            NotificationAction.Review,
            preferenceCategory: NotificationCategory.Collaboration
        ),
        Entry(
            NotificationKinds.CommunicationSupportOpened,
            NotificationCatalogCategory.Work,
            NotificationPriority.High,
            NotificationRecipientPolicy.ByPermission,
            InAppPush,
            false,
            "support_ticket",
            NotificationAction.Open
        ),
        Entry(
            NotificationKinds.CommunicationSupportMessageReceived,
            NotificationCatalogCategory.Work,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.ByPermission,
            InAppPush,
            false,
            "support_ticket",
            NotificationAction.Open
        ),
        Entry(
            NotificationKinds.CommunicationSupportReplyReceived,
            NotificationCatalogCategory.Work,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.ExplicitUser,
            InApp,
            false,
            "support_ticket",
            NotificationAction.Open
        ),
        Entry(
            NotificationKinds.CommunicationSupportClaimed,
            NotificationCatalogCategory.Work,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.ExplicitUser,
            InApp,
            false,
            "support_ticket",
            NotificationAction.Open
        ),
        Entry(
            NotificationKinds.CommunicationSupportResolved,
            NotificationCatalogCategory.Work,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.ExplicitUser,
            InApp,
            false,
            "support_ticket",
            NotificationAction.Open
        ),
        Entry(
            NotificationKinds.CommunicationSupportClosed,
            NotificationCatalogCategory.Work,
            NotificationPriority.Low,
            NotificationRecipientPolicy.ExplicitUser,
            InApp,
            false,
            "support_ticket",
            NotificationAction.Open
        ),
        // Campana obligatoria al agente nuevo; sin correo, igual que los demás avisos de soporte.
        Entry(
            NotificationKinds.CommunicationSupportReassigned,
            NotificationCatalogCategory.Work,
            NotificationPriority.High,
            NotificationRecipientPolicy.ExplicitUser,
            InApp,
            true,
            "support_ticket",
            NotificationAction.Open
        ),
        Entry(
            NotificationKinds.AuthSecurityAlert,
            NotificationCatalogCategory.Security,
            NotificationPriority.Urgent,
            // Correo al afectado; campana al afectado, al owner y a los suscriptores de alertas de seguridad.
            NotificationRecipientPolicy.ByPermission,
            InAppEmail,
            true,
            "security_settings",
            NotificationAction.Review
        ),
        Entry(
            // DV2-22: solo correo al operador; firmar es obligatorio para seguir usando la consola.
            NotificationKinds.AuthOperatorAttestationRequested,
            NotificationCatalogCategory.Security,
            NotificationPriority.High,
            NotificationRecipientPolicy.ExplicitUser,
            Email,
            true,
            "security_settings",
            NotificationAction.Review
        ),
        Entry(
            // DV2-22: correo y campana al dueño y a quien tiene settings.manage en la oficina afectada; obligatorio.
            NotificationKinds.AuthSecurityIncidentOfficeNotice,
            NotificationCatalogCategory.Security,
            NotificationPriority.Urgent,
            NotificationRecipientPolicy.ByPermission,
            InAppEmail,
            true,
            "security_settings",
            NotificationAction.Review
        ),
        Entry(
            // DV2-05: correo y campana al dueño y a quien tiene settings.manage; sin detalle del incidente; obligatorio.
            NotificationKinds.AuthEmergencyAccessStarted,
            NotificationCatalogCategory.Security,
            NotificationPriority.Urgent,
            NotificationRecipientPolicy.ByPermission,
            InAppEmail,
            true,
            "security_settings",
            NotificationAction.Review
        ),
        Entry(
            // F1-10 (PC-03): campana al dueño y a quien tiene settings.manage; sin notas, IP ni operador; obligatorio.
            NotificationKinds.PlatformTaxOffixAccessRecorded,
            NotificationCatalogCategory.Security,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.ByPermission,
            InApp,
            true,
            "taxoffix_access",
            NotificationAction.Review
        ),
        Entry(
            NotificationKinds.AuthEmergencyAccessEnded,
            NotificationCatalogCategory.Security,
            NotificationPriority.High,
            NotificationRecipientPolicy.ByPermission,
            InAppEmail,
            true,
            "security_settings",
            NotificationAction.Review
        ),
        Entry(
            // V2-F3-L03: correo y campana al dueño y a quien tiene settings.manage; sin detalle del incidente; obligatorio.
            NotificationKinds.AuthOfficeSessionsRevoked,
            NotificationCatalogCategory.Security,
            NotificationPriority.Urgent,
            NotificationRecipientPolicy.ByPermission,
            InAppEmail,
            true,
            "security_settings",
            NotificationAction.Review
        ),
        Entry(
            // V2-F8-L10: correo y campana al dueño y a quien tiene settings.manage; sin nombre de archivo; obligatorio.
            NotificationKinds.CloudStorageDmcaNoticeRecorded,
            NotificationCatalogCategory.DocumentsStorage,
            NotificationPriority.Urgent,
            NotificationRecipientPolicy.ByPermission,
            InAppEmail,
            true,
            "file",
            NotificationAction.Review
        ),
        Entry(
            // PB-14 (D-95): una vez al mes, correo y campana al dueño y a quien tiene settings.manage; obligatorio.
            NotificationKinds.CustomerArchivedClientsReviewDue,
            NotificationCatalogCategory.Clients,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.ByPermission,
            InAppEmail,
            true,
            "archived_clients_review",
            NotificationAction.Review
        ),
        Entry(
            // V2-F8: correo y campana a los operadores con platform.system.health.read; un solo aviso al día con todo.
            NotificationKinds.PlatformOpsAlert,
            NotificationCatalogCategory.Security,
            NotificationPriority.Urgent,
            NotificationRecipientPolicy.ByPermission,
            InAppEmail,
            true,
            "security_settings",
            NotificationAction.Review
        ),
        Entry(
            // CP-11: la purga de una oficina se estancó; correo y campana a los operadores con platform.system.health.read.
            NotificationKinds.TenantPurgeStalled,
            NotificationCatalogCategory.Security,
            NotificationPriority.Urgent,
            NotificationRecipientPolicy.ByPermission,
            InAppEmail,
            true,
            "security_settings",
            NotificationAction.Review
        ),
        Entry(
            // Pedido de exportación de una oficina; a los operadores con platform.tenants.exports.release.
            NotificationKinds.OfficeExportRequested,
            NotificationCatalogCategory.Security,
            NotificationPriority.High,
            NotificationRecipientPolicy.ByPermission,
            InAppEmail,
            true,
            "security_settings",
            NotificationAction.Review
        ),
        Entry(
            // El mismo pedido sin respuesta.
            NotificationKinds.OfficeExportRequestWaiting,
            NotificationCatalogCategory.Security,
            NotificationPriority.Urgent,
            NotificationRecipientPolicy.ByPermission,
            InAppEmail,
            true,
            "security_settings",
            NotificationAction.Review
        ),
        Entry(
            // SP-37: alerta de seguridad (inicios fallidos, accesos denegados, rol privilegiado, soporte).
            NotificationKinds.PlatformSecurityAlert,
            NotificationCatalogCategory.Security,
            NotificationPriority.Urgent,
            NotificationRecipientPolicy.ByPermission,
            InAppEmail,
            true,
            "security_settings",
            NotificationAction.Review
        ),
        // Seats: solo correo, apagado por flag (Seats:SlotGating:EmitNotifications=false); sin campana hoy.
        Entry(
            NotificationKinds.AuthUserSlotGated,
            NotificationCatalogCategory.Billing,
            NotificationPriority.High,
            NotificationRecipientPolicy.TenantOwner,
            InAppEmail,
            false,
            "seats",
            NotificationAction.Open
        ),
        // Solo correo, apagado por flag, igual que el anterior.
        Entry(
            NotificationKinds.AuthUserSlotUnlocked,
            NotificationCatalogCategory.Billing,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.TenantOwner,
            InAppEmail,
            false,
            "seats",
            NotificationAction.Open
        ),
        Entry(
            NotificationKinds.SubscriptionStatusChanged,
            NotificationCatalogCategory.Billing,
            NotificationPriority.High,
            NotificationRecipientPolicy.TenantOwner,
            InAppEmail,
            true,
            "billing",
            NotificationAction.Pay
        ),
        Entry(
            NotificationKinds.SubscriptionRenewalUpcoming,
            NotificationCatalogCategory.Billing,
            NotificationPriority.Low,
            NotificationRecipientPolicy.TenantOwner,
            InAppEmail,
            false,
            "billing",
            NotificationAction.Open
        ),
        Entry(
            NotificationKinds.SubscriptionDiscountEnding,
            NotificationCatalogCategory.Billing,
            NotificationPriority.Low,
            NotificationRecipientPolicy.TenantOwner,
            InAppEmail,
            false,
            "billing",
            NotificationAction.Open
        ),
        Entry(
            NotificationKinds.SubscriptionAddOnPrerequisiteLost,
            NotificationCatalogCategory.Billing,
            NotificationPriority.High,
            NotificationRecipientPolicy.TenantOwner,
            InApp,
            false,
            "billing",
            NotificationAction.Open
        ),
        Entry(
            NotificationKinds.PaymentAppPaymentMethodExpiringSoon,
            NotificationCatalogCategory.Billing,
            NotificationPriority.High,
            NotificationRecipientPolicy.TenantOwner,
            InApp,
            false,
            "billing",
            NotificationAction.Pay
        ),
        Entry(
            NotificationKinds.PaymentClientTenantPaymentSucceeded,
            NotificationCatalogCategory.Billing,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.ByPermission,
            InApp,
            false,
            "invoice",
            NotificationAction.Open
        ),
        Entry(
            NotificationKinds.ReferralAttributed,
            NotificationCatalogCategory.Billing,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.TenantOwner,
            InApp,
            false,
            "referral",
            NotificationAction.Open
        ),
        Entry(
            NotificationKinds.ReferralQualified,
            NotificationCatalogCategory.Billing,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.TenantOwner,
            InApp,
            false,
            "referral",
            NotificationAction.Open
        ),
        Entry(
            NotificationKinds.ReferralRewardGranted,
            NotificationCatalogCategory.Billing,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.TenantOwner,
            InAppEmail,
            false,
            "referral",
            NotificationAction.Open
        ),
        Entry(
            NotificationKinds.ReferralRewardRejected,
            NotificationCatalogCategory.Billing,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.TenantOwner,
            InApp,
            false,
            "referral",
            NotificationAction.Open
        ),
        Entry(
            NotificationKinds.ReferralRewardReversed,
            NotificationCatalogCategory.Billing,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.TenantOwner,
            InApp,
            false,
            "referral",
            NotificationAction.Open
        ),
        Entry(
            NotificationKinds.WalletLowBalance,
            NotificationCatalogCategory.Billing,
            NotificationPriority.High,
            NotificationRecipientPolicy.ByPermission,
            InAppEmail,
            false,
            "wallet",
            NotificationAction.Open
        ),
        // Recibo de un cobro a la tarjeta: obligatorio (D4).
        Entry(
            NotificationKinds.WalletAutoRechargeSucceeded,
            NotificationCatalogCategory.Billing,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.ByPermission,
            InAppEmail,
            true,
            "wallet",
            NotificationAction.Open
        ),
        // La pausa no se reintenta sola: la oficina no puede dejar de enterarse.
        Entry(
            NotificationKinds.WalletAutoRechargePaused,
            NotificationCatalogCategory.Billing,
            NotificationPriority.High,
            NotificationRecipientPolicy.ByPermission,
            InAppEmail,
            true,
            "wallet_settings",
            NotificationAction.Review
        ),
        Entry(
            NotificationKinds.WalletAutoRechargeDailyLimitReached,
            NotificationCatalogCategory.Billing,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.ByPermission,
            InAppEmail,
            false,
            "wallet_settings",
            NotificationAction.Open
        ),
        // Aviso previo de una suba de precios (D-20): obligatorio.
        Entry(
            NotificationKinds.WalletPriceIncreaseScheduled,
            NotificationCatalogCategory.Billing,
            NotificationPriority.High,
            NotificationRecipientPolicy.ByPermission,
            InAppEmail,
            true,
            "wallet",
            NotificationAction.Open
        ),
        // Desmiente un aviso obligatorio: también obligatorio.
        Entry(
            NotificationKinds.WalletPriceIncreaseCancelled,
            NotificationCatalogCategory.Billing,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.ByPermission,
            InAppEmail,
            true,
            "wallet",
            NotificationAction.Open
        ),
        // Sin cubrir la deuda no sale ningún mensaje de pago: obligatorio (PW-09).
        Entry(
            NotificationKinds.WalletFrozen,
            NotificationCatalogCategory.Billing,
            NotificationPriority.High,
            NotificationRecipientPolicy.ByPermission,
            InAppEmail,
            true,
            "wallet",
            NotificationAction.Open
        ),
        // La campaña no salió y solo espera 7 días: obligatorio (PW-06).
        Entry(
            NotificationKinds.WalletCampaignPaused,
            NotificationCatalogCategory.Billing,
            NotificationPriority.High,
            NotificationRecipientPolicy.ByPermission,
            InAppEmail,
            true,
            "wallet",
            NotificationAction.Open
        ),
        Entry(
            NotificationKinds.PaymentClientPayoutFailed,
            NotificationCatalogCategory.Billing,
            NotificationPriority.Urgent,
            NotificationRecipientPolicy.ByPermission,
            InAppEmail,
            true,
            "billing",
            NotificationAction.Review
        ),
        Entry(
            NotificationKinds.PaymentClientConnectAccountRestricted,
            NotificationCatalogCategory.Billing,
            NotificationPriority.Urgent,
            NotificationRecipientPolicy.TenantOwner,
            InAppEmail,
            true,
            "billing",
            NotificationAction.Reconnect
        ),
        Entry(
            NotificationKinds.PaymentClientConnectAccountOnboardingRequired,
            NotificationCatalogCategory.Billing,
            NotificationPriority.High,
            NotificationRecipientPolicy.TenantOwner,
            InAppEmail,
            true,
            "billing",
            NotificationAction.Reconnect
        ),
        Entry(
            NotificationKinds.BillingInvoiceSentToCustomer,
            NotificationCatalogCategory.Portal,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.CustomerPortal,
            InAppEmail,
            true,
            "invoice",
            NotificationAction.Pay,
            preferenceCategory: NotificationCategory.Billing
        ),
        Entry(
            NotificationKinds.BillingInvoicePaid,
            NotificationCatalogCategory.Billing,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.ByPermission,
            InApp,
            false,
            "invoice",
            NotificationAction.Open
        ),
        Entry(
            NotificationKinds.BillingInvoicePaymentRejected,
            NotificationCatalogCategory.Billing,
            NotificationPriority.High,
            NotificationRecipientPolicy.ByPermission,
            InApp,
            false,
            "invoice",
            NotificationAction.Review
        ),
        // Sin destinatario: las generaciones las piden servicios (facturas, recibos, resúmenes de formularios), no personas; sin consumer.
        Entry(
            NotificationKinds.DocumentsGenerationFailed,
            NotificationCatalogCategory.DocumentsStorage,
            NotificationPriority.High,
            NotificationRecipientPolicy.ExplicitUser,
            InApp,
            false,
            "document",
            NotificationAction.Review
        ),
        Entry(
            // Revisión anual del WISP (FTC Safeguards): obligación de la oficina, no se apaga en campana ni correo.
            NotificationKinds.TenantWispReviewDue,
            NotificationCatalogCategory.Security,
            NotificationPriority.High,
            NotificationRecipientPolicy.ByPermission,
            InAppEmailPush,
            true,
            "compliance_settings",
            NotificationAction.Review,
            InAppEmail
        ),
        Entry(
            // V2-F5-L09: la oficina cerrada se purga pronto; solo al dueño y obligatorio (la oficina ya no entra).
            NotificationKinds.TenantPurgeNoticeDue,
            NotificationCatalogCategory.Security,
            NotificationPriority.High,
            NotificationRecipientPolicy.TenantOwner,
            InAppEmail,
            true,
            "compliance_settings",
            NotificationAction.Review
        ),
        Entry(
            // CP-08 (D-45): la oficina se cerró; solo correo (la oficina cerrada no tiene campana), obligatorio.
            NotificationKinds.TenantOfficeClosed,
            NotificationCatalogCategory.Security,
            NotificationPriority.High,
            NotificationRecipientPolicy.ByPermission,
            Email,
            true,
            "compliance_settings",
            NotificationAction.Review
        ),
        Entry(
            // CP-03: la oficina se cierra pronto por cancelación o impago; al dueño y a los administradores, obligatorio.
            NotificationKinds.SubscriptionOfficeClosureNoticeDue,
            NotificationCatalogCategory.Billing,
            NotificationPriority.High,
            NotificationRecipientPolicy.ByPermission,
            InAppEmail,
            true,
            "billing",
            NotificationAction.Review
        ),
        Entry(
            // Retiro: el coordinador de seguridad quedó vacante. Designación legal: obligatoria como el WISP.
            NotificationKinds.TenantSecurityCoordinatorVacated,
            NotificationCatalogCategory.Security,
            NotificationPriority.High,
            NotificationRecipientPolicy.ByPermission,
            InAppEmailPush,
            true,
            "compliance_settings",
            NotificationAction.Review,
            InAppEmail
        ),
        Entry(
            // Retiro sin sucesor: agendados pausados; quien administra o envía campañas decide.
            NotificationKinds.CampaignsSchedulesPausedOnOffboarding,
            NotificationCatalogCategory.Work,
            NotificationPriority.High,
            NotificationRecipientPolicy.ByPermission,
            InAppEmailPush,
            false,
            "campaign",
            NotificationAction.Review
        ),
        Entry(
            // Campaña vencida con la oficina sin campañas: en pausa hasta que alguien la reanude o la cancele.
            NotificationKinds.CampaignsScheduleMissed,
            NotificationCatalogCategory.Work,
            NotificationPriority.High,
            NotificationRecipientPolicy.ByPermission,
            InApp,
            false,
            "campaign",
            NotificationAction.Review
        ),
        Entry(
            // Cuota gratuita de Push o In-App al 80 %: dueño y quien administra campañas.
            NotificationKinds.CampaignsChannelQuotaApproaching,
            NotificationCatalogCategory.Work,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.ByPermission,
            InApp,
            false,
            "campaign",
            NotificationAction.Open
        ),
        Entry(
            // Cuota agotada: los envíos nuevos de ese canal no salen hasta el reinicio. Campana y correo.
            NotificationKinds.CampaignsChannelQuotaReached,
            NotificationCatalogCategory.Work,
            NotificationPriority.High,
            NotificationRecipientPolicy.ByPermission,
            InAppEmail,
            false,
            "campaign",
            NotificationAction.Open
        ),
        Entry(
            // External Drive suspendido (gracia de 30 días): dueño y quien administra el almacenamiento.
            NotificationKinds.ExternalDriveSuspended,
            NotificationCatalogCategory.DocumentsStorage,
            NotificationPriority.High,
            NotificationRecipientPolicy.ByPermission,
            InAppEmail,
            false,
            "storage_settings",
            NotificationAction.Open
        ),
        Entry(
            // Faltan 7 días para revocar External Drive.
            NotificationKinds.ExternalDriveGraceEnding,
            NotificationCatalogCategory.DocumentsStorage,
            NotificationPriority.High,
            NotificationRecipientPolicy.ByPermission,
            InAppEmail,
            false,
            "storage_settings",
            NotificationAction.Open
        ),
        Entry(
            // External Drive revocado al vencer la gracia: hay que volver a conectar.
            NotificationKinds.ExternalDriveRevoked,
            NotificationCatalogCategory.DocumentsStorage,
            NotificationPriority.High,
            NotificationRecipientPolicy.ByPermission,
            InAppEmail,
            false,
            "storage_settings",
            NotificationAction.Reconnect
        ),
        Entry(
            // Un formulario no pudo enviar una firma automáticamente por falta de cuota: queda sin enviar.
            NotificationKinds.SignatureAutoSendBlockedByQuota,
            NotificationCatalogCategory.Signatures,
            NotificationPriority.High,
            NotificationRecipientPolicy.ByPermission,
            InAppEmail,
            false,
            "signature_request",
            NotificationAction.Review
        ),
        Entry(
            // Retiro: una solicitud de firma necesita otro preparador (destinatario concreto o admins de firma).
            NotificationKinds.SignaturePreparerAttentionRequired,
            NotificationCatalogCategory.Signatures,
            NotificationPriority.High,
            NotificationRecipientPolicy.ByPermission,
            InAppEmailPush,
            false,
            "signature_request",
            NotificationAction.Review
        ),
        Entry(
            // SP-19 (D-98): los enlaces abiertos que no vencían ahora vencen (admins de firma).
            NotificationKinds.SignatureLinksExpirationAssigned,
            NotificationCatalogCategory.Signatures,
            NotificationPriority.High,
            NotificationRecipientPolicy.ByPermission,
            InAppEmail,
            false,
            "signature_request",
            NotificationAction.Review
        ),
        Entry(
            // Nuevo preparador de una solicitud enviada (y su autor).
            NotificationKinds.SignaturePreparerChanged,
            NotificationCatalogCategory.Signatures,
            NotificationPriority.High,
            NotificationRecipientPolicy.ExplicitUser,
            InAppEmailPush,
            false,
            "signature_request",
            NotificationAction.Open
        ),
        Entry(
            // Retiro: conexión de nube de la oficina ligada a quien ya no está.
            NotificationKinds.CloudStorageConnectionReviewRequired,
            NotificationCatalogCategory.DocumentsStorage,
            NotificationPriority.High,
            NotificationRecipientPolicy.ByPermission,
            InAppEmailPush,
            false,
            "storage_settings",
            NotificationAction.Reconnect
        ),
        Entry(
            // Retiro: buzón de oficina ligado a quien ya no está.
            NotificationKinds.ConnectorsOfficeMailboxReviewRequired,
            NotificationCatalogCategory.Work,
            NotificationPriority.High,
            NotificationRecipientPolicy.ByPermission,
            InAppEmailPush,
            false,
            "mailbox_settings",
            NotificationAction.Reconnect
        ),
        Entry(
            // Retiro sin todos los acuses en plazo: quien gestiona usuarios revisa (puede quedar acceso o trabajo vivo).
            NotificationKinds.AuthOffboardingIncomplete,
            NotificationCatalogCategory.Security,
            NotificationPriority.High,
            NotificationRecipientPolicy.ByPermission,
            InAppEmailPush,
            true,
            "user_management",
            NotificationAction.Review,
            InAppEmail
        ),
        Entry(
            // Lote subido por el staff: solo a quien lo creó.
            NotificationKinds.FinancialImportBatchCompleted,
            NotificationCatalogCategory.Work,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.ExplicitUser,
            InApp,
            false,
            "financial_import_batch",
            NotificationAction.Review,
            preferenceCategory: NotificationCategory.DocumentsAndSignatures
        ),
        Entry(
            // Lote subido desde el portal: acuse al cliente, sin detalle técnico.
            NotificationKinds.FinancialPortalImportBatchCompleted,
            NotificationCatalogCategory.Portal,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.CustomerPortal,
            InApp,
            false,
            "financial_import_batch",
            NotificationAction.Open
        ),
        Entry(
            // Lote subido desde el portal: staff asignado al cliente (owner si no hay asignados).
            NotificationKinds.FinancialPortalImportBatchSubmitted,
            NotificationCatalogCategory.Clients,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.Participants,
            InApp,
            false,
            "financial_import_batch",
            NotificationAction.Review
        ),
        Entry(
            NotificationKinds.CommunicationCallIncoming,
            NotificationCatalogCategory.CalendarMeetings,
            NotificationPriority.Urgent,
            NotificationRecipientPolicy.ExplicitUser,
            Channels(NotificationChannel.Push),
            false,
            "conversation",
            NotificationAction.Open,
            preferenceCategory: NotificationCategory.Collaboration
        ),
        Entry(
            NotificationKinds.CommunicationChatMessage,
            NotificationCatalogCategory.CalendarMeetings,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.Participants,
            Channels(NotificationChannel.Push),
            false,
            "conversation",
            NotificationAction.Open,
            preferenceCategory: NotificationCategory.Collaboration
        ),
        Entry(
            // Campaña «aviso de la oficina» al cliente (Push y bandeja): llega salvo que el cliente la apague.
            NotificationKinds.CampaignOfficeUpdate,
            NotificationCatalogCategory.Portal,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.CustomerPortal,
            Channels(NotificationChannel.Push, NotificationChannel.InApp),
            false,
            "campaign",
            NotificationAction.Open,
            preferenceCategory: NotificationCategory.OfficeUpdates
        ),
        Entry(
            // Campaña «promoción» al cliente: el Push solo llega si el cliente lo activó.
            NotificationKinds.CampaignPromotion,
            NotificationCatalogCategory.Portal,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.CustomerPortal,
            Channels(NotificationChannel.Push, NotificationChannel.InApp),
            false,
            "campaign",
            NotificationAction.Open,
            preferenceCategory: NotificationCategory.Promotions
        ),
    }.ToFrozenDictionary(entry => entry.Kind, StringComparer.Ordinal);

    public static IReadOnlyCollection<NotificationCatalogEntry> All { get; } = Entries.Values.ToArray();

    /// <summary>Interruptores de preferencias con efecto, calculados una vez del catálogo.</summary>
    public static NotificationPreferenceAvailability Availability { get; } = new(All);

    /// <summary>
    /// CA-24: los avisos de la campana de la oficina que nadie puede apagar, con los canales por los que llegan
    /// siempre. Sin los del cliente ni los correos a externos.
    /// </summary>
    public static IReadOnlyList<MandatoryNotice> MandatoryForStaff { get; } =
    [
        .. All.Where(entry =>
                entry.Category != NotificationCatalogCategory.Portal
                && entry.RecipientPolicy != NotificationRecipientPolicy.CustomerPortal
                && entry.AllowedChannels.Contains(NotificationChannel.InApp)
                && !IsForTaxOffixOperators(entry.Kind)
            )
            .Select(entry => new MandatoryNotice(
                entry.Kind,
                entry.PreferenceCategory,
                NotificationCategoryRules.IsLocked(entry.PreferenceCategory)
                    ? [.. entry.AllowedChannels]
                    : [.. entry.AllowedChannels.Where(entry.IsMandatoryFor)]
            ))
            .Where(notice => notice.Channels.Count > 0)
            .OrderBy(notice => notice.Kind, StringComparer.Ordinal),
    ];

    private static bool IsForTaxOffixOperators(string kind) =>
        kind
            is NotificationKinds.PlatformOpsAlert
                or NotificationKinds.TenantPurgeStalled
                or NotificationKinds.OfficeExportRequested
                or NotificationKinds.OfficeExportRequestWaiting
                or NotificationKinds.PlatformSecurityAlert;

    public static bool IsAvailable(
        NotificationCategory category,
        NotificationChannel channel,
        PreferenceAudience audience
    ) => Availability.IsAvailable(category, channel, audience);

    public static bool TryGet(string kind, out NotificationCatalogEntry? entry) => Entries.TryGetValue(kind, out entry);

    public static NotificationCatalogEntry GetRequired(string kind) =>
        Entries.TryGetValue(kind, out var entry)
            ? entry
            : throw new KeyNotFoundException($"Notification kind '{kind}' is not registered.");

    private static NotificationCatalogEntry Entry(
        string kind,
        NotificationCatalogCategory category,
        NotificationPriority priority,
        NotificationRecipientPolicy recipientPolicy,
        IReadOnlySet<NotificationChannel> channels,
        bool isMandatory,
        string resourceType,
        NotificationAction action,
        IReadOnlySet<NotificationChannel>? mandatoryChannels = null,
        NotificationCategory? preferenceCategory = null
    ) =>
        new(
            kind,
            category,
            priority,
            recipientPolicy,
            channels,
            isMandatory,
            $"notif.{kind}.title",
            $"notif.{kind}.body",
            Enum.Parse<NotificationResourceType>(resourceType.Replace("_", string.Empty), true),
            action,
            preferenceCategory ?? DefaultPreferenceCategory(category),
            mandatoryChannels
        );

    // Mapa por defecto entre la categoría del catálogo y la de preferencias; la entrada lo puede declarar.
    private static NotificationCategory DefaultPreferenceCategory(NotificationCatalogCategory category) =>
        category switch
        {
            NotificationCatalogCategory.Security => NotificationCategory.AccountSecurity,
            NotificationCatalogCategory.Work => NotificationCategory.Collaboration,
            NotificationCatalogCategory.Clients => NotificationCategory.DocumentsAndSignatures,
            NotificationCatalogCategory.Signatures => NotificationCategory.DocumentsAndSignatures,
            NotificationCatalogCategory.CalendarMeetings => NotificationCategory.Calendar,
            NotificationCatalogCategory.DocumentsStorage => NotificationCategory.StorageAndQuota,
            NotificationCatalogCategory.Billing => NotificationCategory.Billing,
            NotificationCatalogCategory.Portal => NotificationCategory.DocumentsAndSignatures,
            _ => throw new ArgumentOutOfRangeException(nameof(category), category, null),
        };

    private static IReadOnlySet<NotificationChannel> Channels(params NotificationChannel[] channels) =>
        channels.ToFrozenSet();
}
