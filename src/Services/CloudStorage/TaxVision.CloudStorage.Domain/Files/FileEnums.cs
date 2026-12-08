namespace TaxVision.CloudStorage.Domain.Files;

public enum FileStatus
{
    PendingUpload,
    PendingScan,
    Scanning,
    Available,
    Infected,
    ScanFailed,
    SoftDeleted,

    // Content moderation (no antivirus): IContentScanner.Verdict == PolicyViolation.
    BlockedByPolicy,

    // Content moderation: IContentScanner.Verdict == Uncertain — espera revision humana
    // (storage/admin/content-review) que decide Available vs BlockedByPolicy.
    PendingReview,

    /// <summary>Solo en la respuesta a servicios: el archivo espera espacio (HeldFile). Nunca se guarda en Files.</summary>
    AwaitingSpace,
}

public enum OwnerType
{
    Tenant,
    Customer,
    User,
    Signature,
    Invoice,
    Communication,

    /// <summary>PayFlow (Fase 10) — dueño es un TenantOnboarding en Auth (pre-tenant, no existe
    /// todavía un Tenant real). Usado por el recibo de pago del onboarding, almacenado bajo el
    /// tenant plataforma (<c>PlatformTenant.Id</c>) igual que los templates propios de Scribe.</summary>
    Onboarding,

    /// <summary>
    /// Dueño es un cobro de la suscripción (SaaSPayment en PaymentApp). A diferencia de
    /// <see cref="Onboarding"/>, acá el tenant ya existe y el recibo se guarda bajo el suyo, para que la
    /// autorización de CloudStorage sea la que decide quién lo baja. Se agrega AL FINAL; el enum se
    /// persiste como string, así que no hay valores que correr.
    /// </summary>
    SaaSPayment,

    // Participante externo de Client Forms antes de vincularse a un Customer.
    FormParticipant,
}

public enum FolderType
{
    Documents,
    Receipts,
    Invoices,
    EmailIncoming,
    EmailOutgoing,
    Tasks,
    Signatures,
    Avatars,
    Imports,
    Recordings,

    /// <summary>
    /// Transcripts .txt generados por CommunicationTranscriptWorker (whisper.cpp)
    /// a partir de una grabacion en Recordings. Folder aparte porque
    /// RecordingsPolicy() solo permite .webm/.mp4 — subir un .txt ahi lo
    /// rechazaba siempre por whitelist (UnsupportedType), sin importar que el
    /// archivo fuera legitimo.
    /// </summary>
    Transcripts,
    Backups,

    /// <summary>
    /// HTML/text/design-JSON/preview-PNG de EmailTemplateVersion y EmailLayoutVersion (Scribe Fase 5).
    /// Sin RequiresYear: no son documentos fiscales, son artefactos de contenido versionados por
    /// TemplateKey/VersionNumber en la BD de Scribe, no por año.
    /// </summary>
    Templates,

    /// <summary>
    /// Logo del tenant embebido por Postmaster como inline attachment CID en cada correo saliente
    /// (Tenant_Service_LogoSupport_Plan.md). Sin RequiresYear — no es un documento fiscal, se
    /// reemplaza in-place (un logo activo por tenant).
    /// </summary>
    Branding,
    Other,

    /// <summary>
    /// Notas de voz del chat (Communication). Audio corto webm/opus o mp4/AAC (Safari), subido
    /// mediado por el servicio de Communication. Folder navegable propio (ver SystemFolderCatalog) y
    /// politica de audio propia (VoiceNotesPolicy) — Other no permite audio. Se agrega AL FINAL para
    /// no correr los valores int ya persistidos de los demas FolderType. Sin RequiresYear (no fiscal).
    /// </summary>
    VoiceNotes,

    /// <summary>
    /// Recibos de los cobros de la suscripción de la oficina. Carpeta propia y NO navegable a propósito:
    /// <see cref="Receipts"/> es del gestor documental —los recibos de los clientes—, y mezclar ahí la
    /// facturación de la plataforma confundiría dos cosas distintas. El Account los baja por URL firmada,
    /// que no necesita carpeta. Sin RequiresYear: no es un documento fiscal del cliente.
    /// </summary>
    SaaSReceipts,

    // Adjuntos exclusivos del producto Client Forms.
    ClientForms = 17,

    // Pistas de audio crudas de la grabación server-side (CommunicationRecorder, F7). Solo las sube el
    // recorder y las lee el transcript worker: oculta de listados y papelera, reservada a servicios.
    RecordingTracks = 18,

    // Foto del vehículo del cliente (Mobile). Reservada a servicios y entregada solo por su dueño: fuera de la
    // bóveda y del explorador; visible en File Library con mileage.view.
    VehiclePhotos = 19,
}

public static class FolderTypeRules
{
    public static bool RequiresYear(this FolderType type) =>
        type
            is FolderType.Documents
                or FolderType.Receipts
                or FolderType.Invoices
                or FolderType.EmailIncoming
                or FolderType.EmailOutgoing
                or FolderType.Tasks
                or FolderType.Signatures;

    public static string ToSegment(this FolderType type) =>
        type switch
        {
            FolderType.EmailIncoming => "email-incoming",
            FolderType.EmailOutgoing => "email-outgoing",
            FolderType.ClientForms => "client-forms",
            FolderType.RecordingTracks => "recording-tracks",
            FolderType.VehiclePhotos => "vehicle-photos",
            _ => type.ToString().ToLowerInvariant(),
        };

    public static string ToSegment(this OwnerType type) => type.ToString().ToLowerInvariant();
}
