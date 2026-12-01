namespace BuildingBlocks.Entitlements;

/// <summary>
/// Catálogo tipado de las claves de entitlement: un descriptor por clave, compartido por Subscription y los
/// consumidores .NET. Los valores por defecto siguen en el catálogo de plataforma de Subscription; una prueba
/// vigila que los dos describan las mismas claves. Los módulos (<c>module.{código}</c>) son una familia de
/// features que sale del catálogo de módulos, no de esta lista.
/// <para>
/// Rangos técnicos: los de Communication y Signature son los que ya aplica su código; asientos, invitaciones
/// pendientes y almacenamiento los fijó el dueño (2026-11-29). Ninguna clave existente admite ilimitado.
/// </para>
/// </summary>
public static class EntitlementKeyRegistry
{
    public const string ModulePrefix = "module.";

    private const string Auth = "Auth";
    private const string CloudStorage = "CloudStorage";
    private const string Communication = "Communication";
    private const string Signature = "Signature";
    private const string FinancialInsights = "FinancialInsights";
    private const string Campaigns = "Campaigns";
    private const string Connectors = "Connectors";
    private const string Mobile = "Mobile";

    private const long Kib = 1024L;
    private const long Mib = 1024L * Kib;
    private const long Tib = 1024L * 1024L * Mib;

    public static IReadOnlyList<EntitlementKeyDescriptor> All { get; } =
    [
        Capacity(
            "seats.max",
            EntitlementDataType.Int,
            "seat",
            EntitlementAddOnRule.Sum,
            max: 500,
            Auth,
            EntitlementFailureMode.Open,
            Labels(
                "Staff seats",
                "Team members who can sign in to the CRM.",
                "Asientos del equipo",
                "Miembros del equipo que pueden entrar al CRM."
            )
        ),
        Capacity(
            "invitations.max_pending",
            EntitlementDataType.Int,
            "invitation",
            EntitlementAddOnRule.NotSold,
            max: 500,
            Auth,
            EntitlementFailureMode.Open,
            Labels(
                "Pending invitations",
                "Team invitations that can wait for an answer at the same time.",
                "Invitaciones pendientes",
                "Invitaciones al equipo que pueden esperar respuesta a la vez."
            )
        ),
        Capacity(
            "storage.max_bytes",
            EntitlementDataType.Long,
            "byte",
            EntitlementAddOnRule.Sum,
            max: Tib,
            CloudStorage,
            EntitlementFailureMode.Closed,
            Labels(
                "Storage",
                "Total space for the office's files.",
                "Almacenamiento",
                "Espacio total para los archivos de la oficina."
            )
        ),
        // Communication: rangos de src/Services/Communication/src/domain/settings/technical-limits.ts.
        Limit(
            "communication.max_participants_per_meeting",
            EntitlementDataType.Int,
            "participant",
            min: 2,
            max: 100,
            Communication,
            Labels(
                "Participants per meeting",
                "Most people who can join one meeting.",
                "Participantes por reunión",
                "Máximo de personas en una reunión."
            )
        ),
        Limit(
            "communication.max_meeting_minutes",
            EntitlementDataType.Int,
            "minute",
            min: 5,
            max: 480,
            Communication,
            Labels(
                "Meeting length",
                "Longest a single meeting can last, in minutes.",
                "Duración de la reunión",
                "Máximo de minutos de una reunión."
            )
        ),
        new()
        {
            Key = "communication.max_concurrent_calls",
            Kind = EntitlementKind.Concurrency,
            ValueType = EntitlementDataType.Int,
            Unit = "call",
            Period = EntitlementPeriod.Instant,
            AddOnRule = EntitlementAddOnRule.Max,
            TechnicalMax = 20,
            OwnerContext = Communication,
            FailureMode = EntitlementFailureMode.Closed,
            Labels = Labels(
                "Simultaneous calls",
                "Calls the office can have in progress at the same time.",
                "Llamadas simultáneas",
                "Llamadas que la oficina puede tener en curso a la vez."
            ),
        },
        new()
        {
            Key = "communication.max_monthly_minutes",
            Kind = EntitlementKind.Quota,
            ValueType = EntitlementDataType.Int,
            Unit = "minute",
            Period = EntitlementPeriod.SubscriptionMonth,
            AddOnRule = EntitlementAddOnRule.Sum,
            TechnicalMax = 100_000,
            OwnerContext = Communication,
            FailureMode = EntitlementFailureMode.Closed,
            Labels = Labels(
                "Video call minutes per month",
                "Video call minutes the office can use in each billing month. Audio-only calls do not count.",
                "Minutos de videollamada al mes",
                "Minutos de videollamada que la oficina puede usar en cada mes de facturación. Las llamadas solo de audio no cuentan."
            ),
        },
        // COM-009: cuotas del libro de Communication; grabación y transcripción en Enforce por defecto (2026-12-01).
        new()
        {
            Key = "communication.recording_minutes_per_period",
            Kind = EntitlementKind.Quota,
            ValueType = EntitlementDataType.Int,
            Unit = "minute",
            Period = EntitlementPeriod.SubscriptionMonth,
            AddOnRule = EntitlementAddOnRule.Sum,
            TechnicalMax = 100_000,
            AllowsUnlimited = true,
            OwnerContext = Communication,
            FailureMode = EntitlementFailureMode.Closed,
            Labels = Labels(
                "Recording minutes",
                "Minutes of meetings and calls the office can record in each billing month.",
                "Minutos de grabación",
                "Minutos de reuniones y llamadas que la oficina puede grabar en cada mes de facturación."
            ),
        },
        new()
        {
            Key = "communication.transcript_minutes_per_period",
            Kind = EntitlementKind.Quota,
            ValueType = EntitlementDataType.Int,
            Unit = "minute",
            Period = EntitlementPeriod.SubscriptionMonth,
            AddOnRule = EntitlementAddOnRule.Sum,
            TechnicalMax = 100_000,
            AllowsUnlimited = true,
            OwnerContext = Communication,
            FailureMode = EntitlementFailureMode.Closed,
            Labels = Labels(
                "Transcription minutes",
                "Minutes of recordings the office can transcribe in each billing month.",
                "Minutos de transcripción",
                "Minutos de grabaciones que la oficina puede transcribir en cada mes de facturación."
            ),
        },
        new()
        {
            Key = "communication.max_concurrent_meetings",
            Kind = EntitlementKind.Concurrency,
            ValueType = EntitlementDataType.Int,
            Unit = "meeting",
            Period = EntitlementPeriod.Instant,
            AddOnRule = EntitlementAddOnRule.Max,
            TechnicalMax = 50,
            AllowsUnlimited = true,
            OwnerContext = Communication,
            FailureMode = EntitlementFailureMode.Closed,
            Labels = Labels(
                "Meetings at the same time",
                "Meetings the office can have in progress at the same time.",
                "Reuniones simultáneas",
                "Reuniones que la oficina puede tener en curso a la vez."
            ),
        },
        Feature(
            "communication.calls_enabled",
            EntitlementAddOnRule.Or,
            Communication,
            Labels("Calls", "Audio and video calls.", "Llamadas", "Llamadas de audio y video.")
        ),
        Limit(
            "communication.max_call_minutes",
            EntitlementDataType.Int,
            "minute",
            min: 1,
            max: 480,
            Communication,
            Labels(
                "Call length",
                "Longest a single call can last, in minutes.",
                "Duración de la llamada",
                "Máximo de minutos de una llamada."
            )
        ),
        Feature(
            "communication.support_chat_enabled",
            EntitlementAddOnRule.Or,
            Communication,
            Labels(
                "Support chat",
                "Support conversations in Communication.",
                "Chat de soporte",
                "Conversaciones de soporte en Comunicación."
            )
        ),
        Feature(
            "communication.recording_enabled",
            EntitlementAddOnRule.Or,
            Communication,
            Labels("Recording", "Record meetings and calls.", "Grabación", "Grabar reuniones y llamadas.")
        ),
        Feature(
            "communication.recording_video_enabled",
            EntitlementAddOnRule.Or,
            Communication,
            Labels(
                "Video recording",
                "Record video, not only audio.",
                "Grabación de video",
                "Grabar video, no solo audio."
            )
        ),
        Feature(
            "communication.transcript_enabled",
            EntitlementAddOnRule.Or,
            Communication,
            Labels("Transcripts", "Transcribe recordings.", "Transcripciones", "Transcribir las grabaciones.")
        ),
        RecordingLimit(
            "communication.max_recording_minutes.meeting",
            Labels(
                "Meeting recording length",
                "Longest a single meeting recording can last, in minutes.",
                "Duración de la grabación de reunión",
                "Máximo de minutos de la grabación de una reunión."
            )
        ),
        RecordingLimit(
            "communication.max_recording_minutes.audio_call",
            Labels(
                "Audio call recording length",
                "Longest a single audio call recording can last, in minutes.",
                "Duración de la grabación de llamada de audio",
                "Máximo de minutos de la grabación de una llamada de audio."
            )
        ),
        RecordingLimit(
            "communication.max_recording_minutes.video_call",
            Labels(
                "Video call recording length",
                "Longest a single video call recording can last, in minutes.",
                "Duración de la grabación de videollamada",
                "Máximo de minutos de la grabación de una videollamada."
            )
        ),
        Limit(
            "storage.max_file_bytes",
            EntitlementDataType.Long,
            "byte",
            min: Kib,
            max: 5 * 1024L * Mib,
            CloudStorage,
            Labels(
                "File size",
                "Largest file that can be uploaded.",
                "Tamaño de archivo",
                "Archivo más grande que se puede subir."
            )
        ),
        Limit(
            "storage.file_type_groups",
            EntitlementDataType.String,
            "file_type_group",
            min: null,
            max: null,
            CloudStorage,
            Labels(
                "File types",
                "Groups of file types that can be uploaded.",
                "Tipos de archivo",
                "Grupos de tipos de archivo que se pueden subir."
            )
        ),
        // External Drive (COM-005): una feature para Google Drive, OneDrive y Dropbox; valor de plataforma True.
        Feature(
            "feature.external_drive",
            EntitlementAddOnRule.Or,
            CloudStorage,
            Labels(
                "External Drive",
                "Save copies and backups to Google Drive, OneDrive or Dropbox.",
                "Nube externa",
                "Guardar copias y respaldos en Google Drive, OneDrive o Dropbox."
            )
        ),
        // Signature: rangos de SignatureLimits.Create, DocumentLimits y RetentionPolicy.
        Limit(
            "signature.max_documents_per_request",
            EntitlementDataType.Int,
            "document",
            min: 1,
            max: 100,
            Signature,
            Labels(
                "Documents per request",
                "Most documents in one signature request.",
                "Documentos por solicitud",
                "Máximo de documentos en una solicitud de firma."
            )
        ),
        Limit(
            "signature.max_signers_per_request",
            EntitlementDataType.Int,
            "signer",
            min: 1,
            max: 200,
            Signature,
            Labels(
                "Signers per request",
                "Most signers in one signature request.",
                "Firmantes por solicitud",
                "Máximo de firmantes en una solicitud de firma."
            )
        ),
        Limit(
            "signature.max_pdf_bytes",
            EntitlementDataType.Long,
            "byte",
            min: Kib,
            max: 200 * Mib,
            Signature,
            Labels(
                "PDF size",
                "Largest PDF that can be sent for signature.",
                "Tamaño del PDF",
                "PDF más grande que se puede enviar a firmar."
            )
        ),
        Limit(
            "signature.max_pages_per_document",
            EntitlementDataType.Int,
            "page",
            min: 1,
            max: 1000,
            Signature,
            Labels(
                "Pages per document",
                "Most pages in one document sent for signature.",
                "Páginas por documento",
                "Máximo de páginas de un documento enviado a firmar."
            )
        ),
        Limit(
            "signature.max_token_hours",
            EntitlementDataType.Int,
            "hour",
            min: 1,
            max: 8760,
            Signature,
            Labels(
                "Signing link lifetime",
                "Longest a signing link stays valid, in hours.",
                "Vigencia del enlace de firma",
                "Máximo de horas que un enlace de firma sigue válido."
            )
        ),
        new()
        {
            Key = "signature.min_retention_years",
            Kind = EntitlementKind.Limit,
            ValueType = EntitlementDataType.Int,
            Unit = "year",
            Period = EntitlementPeriod.None,
            AddOnRule = EntitlementAddOnRule.NotSold,
            TechnicalMin = 1,
            TechnicalMax = 20,
            OwnerContext = Signature,
            FailureMode = EntitlementFailureMode.Closed,
            Labels = Labels(
                "Minimum retention",
                "Fewest years signed documents are kept.",
                "Conservación mínima",
                "Mínimo de años que se conservan los documentos firmados."
            ),
        },
        Feature(
            "signature.purge_allowed",
            EntitlementAddOnRule.NotSold,
            Signature,
            Labels(
                "Purge signed documents",
                "Delete signed documents once their retention ends.",
                "Purgar documentos firmados",
                "Borrar los documentos firmados al terminar su conservación."
            )
        ),
        Limit(
            "signature.channels",
            EntitlementDataType.String,
            "channel",
            min: null,
            max: null,
            Signature,
            Labels(
                "Verification channels",
                "Ways a signer can receive the verification code.",
                "Canales de verificación",
                "Formas en que el firmante puede recibir el código de verificación."
            )
        ),
        // COM-007: solicitud enviada por mes de la suscripción; plataforma = unlimited (sin tope al desplegar).
        new()
        {
            Key = "signature.requests_per_period",
            Kind = EntitlementKind.Quota,
            ValueType = EntitlementDataType.Int,
            Unit = "request",
            Period = EntitlementPeriod.SubscriptionMonth,
            AddOnRule = EntitlementAddOnRule.Sum,
            AllowsUnlimited = true,
            OwnerContext = Signature,
            FailureMode = EntitlementFailureMode.Closed,
            Labels = Labels(
                "E-signature requests",
                "Signature requests that can be sent in each billing month.",
                "Solicitudes de firma",
                "Solicitudes de firma que se pueden enviar en cada mes de facturación."
            ),
        },
        new()
        {
            Key = "financial.documents_per_month",
            Kind = EntitlementKind.Quota,
            ValueType = EntitlementDataType.Int,
            Unit = "document",
            Period = EntitlementPeriod.SubscriptionMonth,
            AddOnRule = EntitlementAddOnRule.Sum,
            TechnicalMax = 10_000,
            // COM-F8-AI: Enterprise los trae ilimitados.
            AllowsUnlimited = true,
            OwnerContext = FinancialInsights,
            FailureMode = EntitlementFailureMode.Closed,
            Labels = Labels(
                "AI documents per month",
                "Documents analyzed with AI in each billing month.",
                "Documentos con IA al mes",
                "Documentos analizados con IA en cada mes de facturación."
            ),
        },
        // Campaigns (CMP-013/018): gratis, sin compra ni ilimitado; se amplían solo por excepción de la oficina.
        FreeChannelQuota(
            "campaigns.push_recipients_per_period",
            Labels(
                "Push recipients per month",
                "Clients who can get a campaign push notification in each billing month.",
                "Destinatarios de push al mes",
                "Clientes que pueden recibir un push de campaña en cada mes de facturación."
            )
        ),
        FreeChannelQuota(
            "campaigns.inapp_recipients_per_period",
            Labels(
                "In-app recipients per month",
                "Clients who can get a campaign in-app message in each billing month.",
                "Destinatarios in-app al mes",
                "Clientes que pueden recibir un mensaje in-app de campaña en cada mes de facturación."
            )
        ),
        new()
        {
            Key = "campaigns.max_concurrent_free_runs",
            Kind = EntitlementKind.Concurrency,
            ValueType = EntitlementDataType.Int,
            Unit = "campaign",
            Period = EntitlementPeriod.Instant,
            AddOnRule = EntitlementAddOnRule.NotSold,
            TechnicalMax = 5,
            OwnerContext = Campaigns,
            FailureMode = EntitlementFailureMode.Closed,
            Billable = false,
            Labels = Labels(
                "Simultaneous push and in-app campaigns",
                "Campaigns with push or in-app messages that can be sending at the same time.",
                "Campañas push e in-app simultáneas",
                "Campañas con push o mensajes in-app que pueden estar enviándose a la vez."
            ),
        },
        // COM-011: nunca desconecta un buzón existente; solo impide conectar más al tope.
        new()
        {
            Key = "email.max_connected_mailboxes",
            Kind = EntitlementKind.Capacity,
            ValueType = EntitlementDataType.Int,
            Unit = "mailbox",
            Period = EntitlementPeriod.None,
            AddOnRule = EntitlementAddOnRule.Sum,
            TechnicalMax = 1000,
            AllowsUnlimited = true,
            OwnerContext = Connectors,
            FailureMode = EntitlementFailureMode.Closed,
            Labels = Labels(
                "Connected mailboxes",
                "Mailboxes the office can connect at the same time.",
                "Buzones conectados",
                "Buzones que la oficina puede tener conectados a la vez."
            ),
        },
        // Inv. 08 F4: clientes con cuenta de portal o app (activas + invitaciones vigentes). Nunca corta a quien ya
        // tiene acceso; solo impide dar más al tope. Sin dato, abierto.
        new()
        {
            Key = "clients.max_portal_accounts",
            Kind = EntitlementKind.Capacity,
            ValueType = EntitlementDataType.Int,
            Unit = "client",
            Period = EntitlementPeriod.None,
            AddOnRule = EntitlementAddOnRule.Sum,
            TechnicalMax = 100_000,
            OwnerContext = Auth,
            FailureMode = EntitlementFailureMode.Open,
            Labels = Labels(
                "Clients with access",
                "Clients who can use the web portal or the mobile app.",
                "Clientes con acceso",
                "Clientes que pueden usar el portal web o la app móvil."
            ),
        },
        // COM-014b: acceso por aplicación; lo hace cumplir la Inv. 05. Sin dato, abierto.
        AccessFeature(
            "access.client_portal",
            Auth,
            Labels(
                "Client web portal",
                "Clients can sign in to the web portal.",
                "Portal web del cliente",
                "Los clientes pueden entrar al portal web."
            )
        ),
        AccessFeature(
            "access.client_mobile",
            Mobile,
            Labels(
                "Client mobile app",
                "Clients can use the mobile app.",
                "App móvil del cliente",
                "Los clientes pueden usar la app móvil."
            )
        ),
        AccessFeature(
            "access.crm_mobile",
            Mobile,
            Labels(
                "CRM mobile app",
                "The team can use the CRM mobile app.",
                "App móvil del CRM",
                "El equipo puede usar la app móvil del CRM."
            )
        ),
    ];

    private static readonly Dictionary<string, EntitlementKeyDescriptor> ByKey = All.ToDictionary(
        descriptor => descriptor.Key,
        StringComparer.Ordinal
    );

    public static EntitlementKeyDescriptor? Find(string? key) =>
        key is not null && ByKey.TryGetValue(key, out var descriptor) ? descriptor : null;

    public static bool IsModuleKey(string? key) =>
        key is not null && key.StartsWith(ModulePrefix, StringComparison.Ordinal);

    /// <summary>Fijar o quitar una excepción sobre esta clave exige el permiso de conceder features.</summary>
    public static bool RequiresFeatureGrant(string? key) =>
        IsModuleKey(key?.Trim()) || Find(key?.Trim())?.Kind == EntitlementKind.Feature;

    private static EntitlementKeyDescriptor Capacity(
        string key,
        EntitlementDataType valueType,
        string unit,
        EntitlementAddOnRule addOnRule,
        long max,
        string owner,
        EntitlementFailureMode failureMode,
        EntitlementLabels labels
    ) =>
        new()
        {
            Key = key,
            Kind = EntitlementKind.Capacity,
            ValueType = valueType,
            Unit = unit,
            Period = EntitlementPeriod.None,
            AddOnRule = addOnRule,
            TechnicalMax = max,
            OwnerContext = owner,
            FailureMode = failureMode,
            Labels = labels,
        };

    private static EntitlementKeyDescriptor Limit(
        string key,
        EntitlementDataType valueType,
        string unit,
        long? min,
        long? max,
        string owner,
        EntitlementLabels labels
    ) =>
        new()
        {
            Key = key,
            Kind = EntitlementKind.Limit,
            ValueType = valueType,
            Unit = unit,
            Period = EntitlementPeriod.PerOperation,
            AddOnRule = EntitlementAddOnRule.NotSold,
            TechnicalMin = min,
            TechnicalMax = max,
            OwnerContext = owner,
            FailureMode = EntitlementFailureMode.Closed,
            Labels = labels,
        };

    private static EntitlementKeyDescriptor FreeChannelQuota(string key, EntitlementLabels labels) =>
        new()
        {
            Key = key,
            Kind = EntitlementKind.Quota,
            ValueType = EntitlementDataType.Int,
            Unit = "recipient",
            Period = EntitlementPeriod.SubscriptionMonth,
            AddOnRule = EntitlementAddOnRule.NotSold,
            TechnicalMax = 500_000,
            OwnerContext = Campaigns,
            FailureMode = EntitlementFailureMode.Closed,
            Billable = false,
            Labels = labels,
        };

    private static EntitlementKeyDescriptor RecordingLimit(string key, EntitlementLabels labels) =>
        Limit(key, EntitlementDataType.Int, "minute", min: 1, max: 240, Communication, labels);

    private static EntitlementKeyDescriptor Feature(
        string key,
        EntitlementAddOnRule addOnRule,
        string owner,
        EntitlementLabels labels
    ) =>
        new()
        {
            Key = key,
            Kind = EntitlementKind.Feature,
            ValueType = EntitlementDataType.Bool,
            Period = EntitlementPeriod.None,
            AddOnRule = addOnRule,
            OwnerContext = owner,
            FailureMode = EntitlementFailureMode.Closed,
            Labels = labels,
        };

    // Feature de acceso: se vende con Or y, sin dato, deja pasar (APP-010).
    private static EntitlementKeyDescriptor AccessFeature(string key, string owner, EntitlementLabels labels) =>
        Feature(key, EntitlementAddOnRule.Or, owner, labels) with
        {
            FailureMode = EntitlementFailureMode.Open,
        };

    private static EntitlementLabels Labels(string enName, string enDescription, string esName, string esDescription) =>
        new(new EntitlementLabel(enName, enDescription), new EntitlementLabel(esName, esDescription));
}
