using BuildingBlocks.Messaging.ClientFormsIntegrationEvents;
using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.CloudStorageIntegrationEvents;

[MessageIdentity("BuildingBlocks.Messaging.CloudStorageIntegrationEvents.FileAvailableIntegrationEvent")]
public sealed record FileAvailableIntegrationEvent : IntegrationEvent
{
    public required Guid FileId { get; init; }
    public required string ObjectKey { get; init; }
    public required string ContentType { get; init; }
    public required long SizeBytes { get; init; }
    public required string ChecksumSha256 { get; init; }
    public required Guid CreatedBy { get; init; }

    // Los tres opcionales, no `required`: un envelope ya escrito en el outbox durable no trae estos
    // miembros, y exigirlos lo dejaría sin poder deserializar tras el deploy. Sin ellos el consumidor
    // sólo sabe QUÉ archivo llegó, no de quién es — que es lo que necesita quien no originó la subida.
    /// <summary>Debe matchear el enum OwnerType de CloudStorage.Domain — misma convención que SaveFileRequested.</summary>
    public string? OwnerType { get; init; }

    public Guid? OwnerId { get; init; }

    public Guid? FolderId { get; init; }
    public string? FolderType { get; init; }
    public string? OriginalName { get; init; }
    public int? TaxYear { get; init; }
}

[MessageIdentity("BuildingBlocks.Messaging.CloudStorageIntegrationEvents.FileInfectedDetectedIntegrationEvent")]
public sealed record FileInfectedDetectedIntegrationEvent : IntegrationEvent
{
    public required Guid FileId { get; init; }
    public required string ObjectKey { get; init; }
    public required string ScanReport { get; init; }
    public string? OwnerType { get; init; }
    public Guid? OwnerId { get; init; }
    public string? FolderType { get; init; }
}

/// <summary>
/// Publicado por IContentScanner (moderacion de contenido, no antivirus)
/// cuando el verdict es PolicyViolation. Objeto ya movido a QuarantineBucket.
/// </summary>
[MessageIdentity("BuildingBlocks.Messaging.CloudStorageIntegrationEvents.FileBlockedByPolicyIntegrationEvent")]
public sealed record FileBlockedByPolicyIntegrationEvent : IntegrationEvent
{
    public required Guid FileId { get; init; }
    public required string ObjectKey { get; init; }
    public required string PolicyReason { get; init; }
    public required Guid CreatedBy { get; init; }
    public string? OwnerType { get; init; }
    public Guid? OwnerId { get; init; }
    public string? FolderType { get; init; }
}

[MessageIdentity("BuildingBlocks.Messaging.CloudStorageIntegrationEvents.FileScanFailedIntegrationEvent")]
public sealed record FileScanFailedIntegrationEvent : IntegrationEvent
{
    public required Guid FileId { get; init; }
    public required string ObjectKey { get; init; }
    public required string Reason { get; init; }
    public string? OwnerType { get; init; }
    public Guid? OwnerId { get; init; }
    public string? FolderType { get; init; }
    public Guid? CreatedBy { get; init; }
}

/// <summary>
/// Publicado cuando IContentScanner devuelve Uncertain — requiere revision
/// humana. No hay flujo de reviewer en el MVP (NoOpContentScanner nunca lo
/// dispara); el evento existe para que Notification pueda alertar a
/// compliance en cuanto exista un scanner real.
/// </summary>
[MessageIdentity("BuildingBlocks.Messaging.CloudStorageIntegrationEvents.FilePendingReviewIntegrationEvent")]
public sealed record FilePendingReviewIntegrationEvent : IntegrationEvent
{
    public required Guid FileId { get; init; }
    public required string ObjectKey { get; init; }
    public required string Reason { get; init; }

    // Aditivos (T-20): quién subió y dónde, para avisarle al dueño sin consultar CloudStorage.
    public Guid? CreatedBy { get; init; }
    public string? OwnerType { get; init; }
    public Guid? OwnerId { get; init; }
    public string? FolderType { get; init; }
}

[MessageIdentity("BuildingBlocks.Messaging.CloudStorageIntegrationEvents.FileDeletedIntegrationEvent")]
public sealed record FileDeletedIntegrationEvent : IntegrationEvent
{
    public required Guid FileId { get; init; }
    public required Guid CreatedBy { get; init; }
}

/// <summary>
/// Publicado al restaurar un archivo desde la papelera (Fase C1) — contraparte de
/// FileDeletedIntegrationEvent. Sin consumer todavia; existe para que servicios
/// que reaccionaron al borrado (ej. Communication marcando un adjunto como
/// eliminado en el chat) puedan revertir ese estado cuando se conecte uno.
/// </summary>
[MessageIdentity("BuildingBlocks.Messaging.CloudStorageIntegrationEvents.FileRestoredIntegrationEvent")]
public sealed record FileRestoredIntegrationEvent : IntegrationEvent
{
    public required Guid FileId { get; init; }
    public required Guid CreatedBy { get; init; }
}

[MessageIdentity("BuildingBlocks.Messaging.CloudStorageIntegrationEvents.StorageLimitExceededIntegrationEvent")]
public sealed record StorageLimitExceededIntegrationEvent : IntegrationEvent
{
    public required long AttemptedFileSizeBytes { get; init; }
    public required long UsedBytes { get; init; }
    public required long ReservedBytes { get; init; }
    public required long MaxBytes { get; init; }
}

[MessageIdentity("BuildingBlocks.Messaging.CloudStorageIntegrationEvents.FileAccessAuditedIntegrationEvent")]
public sealed record FileAccessAuditedIntegrationEvent : IntegrationEvent
{
    public required Guid FileId { get; init; }
    public required Guid ActorId { get; init; }
    public required string Action { get; init; }
    public required string Outcome { get; init; }
    public string? IpAddress { get; init; }
}

/// <summary>Fase C3/C4 — publicado al crear un link de compartir (archivo o carpeta).</summary>
[MessageIdentity("BuildingBlocks.Messaging.CloudStorageIntegrationEvents.ShareLinkCreatedIntegrationEvent")]
public sealed record ShareLinkCreatedIntegrationEvent : IntegrationEvent
{
    public required Guid ShareLinkId { get; init; }
    public required Guid ResourceId { get; init; }
    public required string ResourceType { get; init; }
    public required string Visibility { get; init; }
    public required Guid CreatedByUserId { get; init; }
}

/// <summary>
/// Publicado UNA VEZ POR DESTINATARIO cuando se crea un link con visibility ExternalRecipients.
/// Notification lo consume para emailar la página pública `/s/{token}?email=` al destinatario.
/// Mismo patrón que SignerInvitedIntegrationEvent: el <see cref="PlainToken"/> es PII de bajo
/// riesgo que viaja solo por el bus interno (outbox durable) — no se persiste en claro ni se
/// loggea por encima de Debug.
/// </summary>
[MessageIdentity(
    "BuildingBlocks.Messaging.CloudStorageIntegrationEvents.ShareLinkExternalRecipientInvitedIntegrationEvent"
)]
public sealed record ShareLinkExternalRecipientInvitedIntegrationEvent : IntegrationEvent
{
    public required Guid ShareLinkId { get; init; }
    public required Guid FileId { get; init; }
    public required string Email { get; init; }
    public required string PlainToken { get; init; }
    public required string FileName { get; init; }

    /// <summary>"View" o "Download".</summary>
    public required string Permission { get; init; }
    public required DateTime ExpiresAtUtc { get; init; }

    /// <summary>Idioma elegido por quien comparte, "Es" o "En".</summary>
    public required string Language { get; init; }
}

/// <summary>
/// SP-06: código de un solo uso para que un destinatario externo abra el enlace. El correo y el
/// código viajan cifrados y atados al tenant y al reto; Notification no manda nada si no abre.
/// </summary>
[MessageIdentity("cloudstorage.share_recipient_code_requested.v1")]
public sealed record ShareRecipientCodeRequestedIntegrationEvent : IntegrationEvent
{
    public required Guid ShareLinkId { get; init; }
    public required Guid ChallengeId { get; init; }
    public required DateTime ExpiresAtUtc { get; init; }
    public required ProtectedPayload Payload { get; init; }
}

/// <summary>Contenido cifrado del código del destinatario externo.</summary>
public sealed record ShareRecipientCodePayload(string Email, string Code, string Language = "En");

public static class ShareRecipientCodeSchemas
{
    public const string Code = "storage.share_recipient_code.v1";

    // Atadura por clave (tenant + reto), como la de los eventos de cuenta de Auth.
    public static ProtectedPayloadBinding Binding(Guid tenantId, Guid challengeId) =>
        new(tenantId, null, null, IdempotencyKey: $"storage.share_recipient_code:{challengeId:N}");
}

[MessageIdentity("BuildingBlocks.Messaging.CloudStorageIntegrationEvents.ShareLinkRevokedIntegrationEvent")]
public sealed record ShareLinkRevokedIntegrationEvent : IntegrationEvent
{
    public required Guid ShareLinkId { get; init; }
    public required Guid ResourceId { get; init; }
    public required string ResourceType { get; init; }
}

/// <summary>
/// Fase C4 — publicado cuando un archivo se agrega (por move) a una carpeta que
/// ya tiene un ShareLink Public activo (directo o heredado de un ancestro
/// recursivo). AutoCovered indica si AppliesToFutureItems ya lo deja accesible
/// por ese link, o si solo es un aviso porque el link no cubre items nuevos.
/// </summary>
[MessageIdentity("BuildingBlocks.Messaging.CloudStorageIntegrationEvents.ShareLinkFolderItemAddedIntegrationEvent")]
public sealed record ShareLinkFolderItemAddedIntegrationEvent : IntegrationEvent
{
    public required Guid ShareLinkId { get; init; }
    public required Guid FolderId { get; init; }
    public required Guid FileId { get; init; }
    public required bool AutoCovered { get; init; }

    /// <summary>Dueño del archivo (FileObject.CreatedBy) — a quien le interesa saber que su archivo quedo cubierto por un link publico, no el creador del ShareLink.</summary>
    public required Guid CreatedByUserId { get; init; }
}

/// <summary>Publicado cada vez que un link se resuelve exitosamente (publico o privado) y sirve una presigned URL.</summary>
[MessageIdentity("BuildingBlocks.Messaging.CloudStorageIntegrationEvents.ShareLinkAccessedIntegrationEvent")]
public sealed record ShareLinkAccessedIntegrationEvent : IntegrationEvent
{
    public required Guid ShareLinkId { get; init; }
    public required Guid FileId { get; init; }
    public required string Channel { get; init; }

    /// <summary>Dueño del archivo (FileObject.CreatedBy) — a quien le interesa saber que alguien accedio a su archivo compartido.</summary>
    public required Guid CreatedByUserId { get; init; }
}

/// <summary>
/// Publicado en cualquier intento de resolucion denegado (token invalido, revocado,
/// agotado, expirado, tenant/identidad no autorizados, etc). Deliberadamente NO
/// distingue el motivo exacto en un campo estructurado mas alla de Reason (texto
/// libre para logging/alertas) — el endpoint sigue devolviendo el mismo 404
/// generico al cliente (anti-enumeracion, ver ShareAccessResult.Denied); esto es
/// solo para que un consumidor externo (SIEM/alertas) pueda reaccionar.
/// </summary>
[MessageIdentity("BuildingBlocks.Messaging.CloudStorageIntegrationEvents.ShareLinkAccessDeniedIntegrationEvent")]
public sealed record ShareLinkAccessDeniedIntegrationEvent : IntegrationEvent
{
    public required string Channel { get; init; }
    public required string Reason { get; init; }
    public Guid? ShareLinkId { get; init; }
}

/// <summary>
/// Publicado cuando una resolucion descubre que el link ya vencio (ExpiresAtUtc
/// paso). Subconjunto de ShareLinkAccessDenied con semantica mas especifica — la
/// expiracion se sigue evaluando siempre en vivo (ver ShareLink.IsExpired), no hay
/// un job que la detecte proactivamente; este evento se dispara en el momento en
/// que un acceso real la encuentra.
/// </summary>
[MessageIdentity("BuildingBlocks.Messaging.CloudStorageIntegrationEvents.ShareLinkExpiredIntegrationEvent")]
public sealed record ShareLinkExpiredIntegrationEvent : IntegrationEvent
{
    public required Guid ShareLinkId { get; init; }
    public required Guid ResourceId { get; init; }
    public required DateTime ExpiresAtUtc { get; init; }

    /// <summary>
    /// Creador del ShareLink (ShareLink.CreatedByUserId), NO el dueño del archivo/carpeta —
    /// a esta altura solo el link esta cargado en memoria (ResourceId puede ser un FileId o
    /// un FolderId segun ResourceType), resolver el dueño real del recurso exigiria una
    /// consulta nueva. El creador del link es quien de todas formas quiere saber que su
    /// link vencio.
    /// </summary>
    public required Guid CreatedByUserId { get; init; }
}

/// <summary>Fase C4 (completitud) — publicado al cambiar el Permission de un link ya creado.</summary>
[MessageIdentity("BuildingBlocks.Messaging.CloudStorageIntegrationEvents.ShareLinkPermissionChangedIntegrationEvent")]
public sealed record ShareLinkPermissionChangedIntegrationEvent : IntegrationEvent
{
    public required Guid ShareLinkId { get; init; }
    public required Guid ResourceId { get; init; }
    public required string OldPermission { get; init; }
    public required string NewPermission { get; init; }
}

/// <summary>
/// Fase L1.3 — publicado cuando el equipo legal registra un takedown DMCA.
/// A diferencia de FileBlockedByPolicyIntegrationEvent, el objeto NO se mueve a
/// QuarantineBucket (sigue en MainBucket, solo se bloquea el acceso a nivel de
/// aplicacion) — evento propio para no mentirle a los consumidores sobre eso.
/// </summary>
[MessageIdentity("BuildingBlocks.Messaging.CloudStorageIntegrationEvents.FileBlockedByDmcaTakedownIntegrationEvent")]
public sealed record FileBlockedByDmcaTakedownIntegrationEvent : IntegrationEvent
{
    public required Guid FileId { get; init; }
    public required Guid DmcaNoticeId { get; init; }
    public required Guid CreatedBy { get; init; }
}

/// <summary>Fase L1.3 — publicado cuando el equipo legal reinstala un archivo tras resolver un expediente DMCA.</summary>
[MessageIdentity("BuildingBlocks.Messaging.CloudStorageIntegrationEvents.FileReinstatedFromTakedownIntegrationEvent")]
public sealed record FileReinstatedFromTakedownIntegrationEvent : IntegrationEvent
{
    public required Guid FileId { get; init; }
    public required Guid DmcaNoticeId { get; init; }
    public required Guid CreatedBy { get; init; }
}

/// <summary>
/// Fase 1B — publicado cuando el equipo legal coloca un legal hold sobre un archivo
/// (retencion obligatoria, bloquea borrado/expiracion). SetLegalHoldHandler no
/// publicaba nada antes, solo dejaba audit interno.
/// </summary>
[MessageIdentity("BuildingBlocks.Messaging.CloudStorageIntegrationEvents.LegalHoldPlacedIntegrationEvent")]
public sealed record LegalHoldPlacedIntegrationEvent : IntegrationEvent
{
    public required Guid FileId { get; init; }
    public required Guid CreatedBy { get; init; }
    public required Guid ActorId { get; init; }
    public string? Reason { get; init; }
}

/// <summary>Fase 1B — contraparte de LegalHoldPlacedIntegrationEvent, publicado al levantar el hold.</summary>
[MessageIdentity("BuildingBlocks.Messaging.CloudStorageIntegrationEvents.LegalHoldLiftedIntegrationEvent")]
public sealed record LegalHoldLiftedIntegrationEvent : IntegrationEvent
{
    public required Guid FileId { get; init; }
    public required Guid CreatedBy { get; init; }
    public required Guid ActorId { get; init; }
}

/// <summary>
/// Fase 1B — publicado cuando el uploader/tenant disputa un takedown DMCA recibido
/// (contranotificacion). SubmitDmcaCounterNoticeHandler no publicaba nada antes; el
/// equipo legal solo se enteraba si consultaba la UI a mano.
/// </summary>
[MessageIdentity("BuildingBlocks.Messaging.CloudStorageIntegrationEvents.DmcaCounterNoticeSubmittedIntegrationEvent")]
public sealed record DmcaCounterNoticeSubmittedIntegrationEvent : IntegrationEvent
{
    public required Guid FileId { get; init; }
    public required Guid DmcaNoticeId { get; init; }
    public required Guid CreatedBy { get; init; }
}

/// <summary>
/// Fase D0 — reemplaza el patron HTTP+M2M (initiate/PUT/complete) para servicios de
/// negocio que ya subieron el objeto directo a MinIO con credenciales propias (IAM
/// scoped a su prefijo dentro de TempBucket, ej. taxvision-temp/signature/*). El
/// FileId lo genera el SERVICIO LLAMADOR, no CloudStorage: sin eso el llamador no
/// podria referenciar el archivo en su propio aggregate antes de que el scan
/// asincrono termine (ver SignatureRequestCompletedConsumer en Signature, que marca
/// SealedFileId en el mismo instante que sube el archivo). Ese mismo FileId sirve de
/// idempotencia — no hace falta un IdempotencyKey aparte: un redelivery con el mismo
/// FileId choca contra la unique constraint (Id/ObjectKey) y SaveFileFromSourceHandler
/// lo trata como no-op.
/// </summary>
[MessageIdentity("BuildingBlocks.Messaging.CloudStorageIntegrationEvents.SaveFileRequestedIntegrationEvent")]
public sealed record SaveFileRequestedIntegrationEvent : IntegrationEvent
{
    public required Guid FileId { get; init; }

    /// <summary>Nombre corto del servicio llamador (ej. "signature") — solo para auditoria/logs, no gobierna autorizacion (eso lo hace el IAM de MinIO).</summary>
    public required string RequestingService { get; init; }
    public required string SourceBucket { get; init; }
    public required string SourceObjectKey { get; init; }
    public required Guid ActorId { get; init; }

    /// <summary>Debe matchear el enum OwnerType de CloudStorage.Domain (no referenciable desde BuildingBlocks) — mismo criterio que SignaturePdfUpload.</summary>
    public required string OwnerType { get; init; }
    public Guid? OwnerId { get; init; }

    /// <summary>Debe matchear el enum FolderType de CloudStorage.Domain.</summary>
    public required string FolderType { get; init; }
    public int? TaxYear { get; init; }
    public required string OriginalName { get; init; }
    public required string ContentType { get; init; }
    public required long SizeBytes { get; init; }

    /// <summary>Recurso de negocio del que nace el archivo (p. ej. "signature_request"). Opcional.</summary>
    public string? SourceResourceType { get; init; }
    public Guid? SourceResourceId { get; init; }

    /// <summary>Qué es el archivo dentro del recurso (p. ej. "sealed"). Opcional.</summary>
    public string? SourceRole { get; init; }

    /// <summary>Cliente al que pertenece cuando el dueño no es Customer. Opcional.</summary>
    public Guid? RelatedCustomerId { get; init; }

    /// <summary>Espacio apartado antes para esta operación: el archivo lo usa en vez del espacio libre. Opcional.</summary>
    public Guid? ReservationId { get; init; }
}

/// <summary>
/// La operación que apartó espacio empezó de verdad: la reserva deja de ser provisional. Sin esto, vence sola en minutos.
/// </summary>
[MessageIdentity("cloudstorage.storage_reservation_confirmed.v1")]
public sealed record StorageReservationConfirmedIntegrationEvent : IntegrationEvent
{
    public required Guid ReservationId { get; init; }
}

/// <summary>La operación terminó, se canceló o venció: lo que no usó de su reserva vuelve a estar libre.</summary>
[MessageIdentity("cloudstorage.storage_reservation_released.v1")]
public sealed record StorageReservationReleasedIntegrationEvent : IntegrationEvent
{
    public required Guid ReservationId { get; init; }
}

/// <summary>
/// CloudStorage descartó un <see cref="SaveFileRequestedIntegrationEvent"/> (datos inválidos, archivo
/// vacío, política de subida, cuota o registro): ese <see cref="FileId"/> nunca existirá. El servicio
/// que lo pidió ya pudo apuntarlo en su aggregate (el FileId lo elige él), así que debe soltarlo.
/// </summary>
[MessageIdentity("BuildingBlocks.Messaging.CloudStorageIntegrationEvents.FileSaveRejectedIntegrationEvent")]
public sealed record FileSaveRejectedIntegrationEvent : IntegrationEvent
{
    public required Guid FileId { get; init; }

    /// <summary>El <c>RequestingService</c> del pedido original.</summary>
    public required string RequestingService { get; init; }
    public string? OwnerType { get; init; }
    public Guid? OwnerId { get; init; }
    public string? FolderType { get; init; }

    /// <summary>Motivo (p. ej. "EmptyFile", "UploadPolicy", "StorageQuota.Exceeded").</summary>
    public required string Reason { get; init; }
}

/// <summary>
/// El archivo de un <see cref="SaveFileRequestedIntegrationEvent"/> no cupo en la cuota, pero no se descartó:
/// CloudStorage guarda sus bytes y lo termina de guardar con el mismo <see cref="FileId"/> cuando haya espacio. El
/// servicio que lo pidió no debe generarlo otra vez ni darlo por perdido.
/// </summary>
[MessageIdentity("cloudstorage.file_held_for_quota.v1")]
public sealed record FileHeldForQuotaIntegrationEvent : IntegrationEvent
{
    public required Guid FileId { get; init; }
    public required string RequestingService { get; init; }
    public string? OwnerType { get; init; }
    public Guid? OwnerId { get; init; }
    public string? FolderType { get; init; }
    public required long SizeBytes { get; init; }
    public required string Reason { get; init; }
}

/// <summary>El almacenamiento de la oficina llegó a un nivel de aviso (80, 95 o 100). Una vez por nivel.</summary>
[MessageIdentity("cloudstorage.storage_usage_level_reached.v1")]
public sealed record StorageUsageLevelReachedIntegrationEvent : IntegrationEvent
{
    public required int LevelPercent { get; init; }
    public required long UsedBytes { get; init; }
    public required long ReservedBytes { get; init; }
    public required long MaxBytes { get; init; }
}

/// <summary>Hay archivos nuevos en espera de espacio. Trae el total en espera; como mucho uno por hora y oficina.</summary>
[MessageIdentity("cloudstorage.held_files_waiting.v1")]
public sealed record HeldFilesWaitingIntegrationEvent : IntegrationEvent
{
    public required int SignatureCount { get; init; }

    /// <summary>Facturas, recibos y formularios.</summary>
    public required int DocumentCount { get; init; }

    /// <summary>Grabaciones, pistas y transcripciones.</summary>
    public required int RecordingCount { get; init; }
    public required long WaitingBytes { get; init; }
    public required DateTime WaitingSinceUtc { get; init; }
    public required long UsedBytes { get; init; }
    public required long ReservedBytes { get; init; }
    public required long MaxBytes { get; init; }
}

/// <summary>Ya no queda nada en espera en la oficina: hubo espacio y se guardó.</summary>
[MessageIdentity("cloudstorage.held_files_saved.v1")]
public sealed record HeldFilesSavedIntegrationEvent : IntegrationEvent
{
    public required long FileCount { get; init; }
}

/// <summary>Grabaciones en espera que se borrarán si no hay espacio antes de <see cref="DeletesAtUtc"/>.</summary>
[MessageIdentity("cloudstorage.held_recordings_expiring.v1")]
public sealed record HeldRecordingsExpiringIntegrationEvent : IntegrationEvent
{
    public required int FileCount { get; init; }
    public required DateTime DeletesAtUtc { get; init; }
}

/// <summary>
/// Migración: pide a CloudStorage re-asignar el dueño lógico de un archivo ya catalogado
/// (OwnerType/OwnerId), sin mover el objeto físico. Lo publica Signature para que los
/// documentos firmados existentes (guardados como OwnerType=Signature antes del fix)
/// pasen a pertenecer al cliente y aparezcan bajo su carpeta en Documents. El consumer
/// re-resuelve además la carpeta de sistema del nuevo dueño.
/// </summary>
[MessageIdentity("BuildingBlocks.Messaging.CloudStorageIntegrationEvents.ReassignFileOwnerRequestedIntegrationEvent")]
public sealed record ReassignFileOwnerRequestedIntegrationEvent : IntegrationEvent
{
    public required Guid FileId { get; init; }

    /// <summary>Debe matchear el enum OwnerType de CloudStorage.Domain.</summary>
    public required string NewOwnerType { get; init; }
    public Guid? NewOwnerId { get; init; }
    public required Guid ActorId { get; init; }
}

/// <summary>
/// El servicio dueño declara a qué recurso de negocio pertenece un archivo ya catalogado (o cambia su rol).
/// CloudStorage lo guarda en la fila; no mueve el objeto. Idempotente.
/// </summary>
[MessageIdentity("cloudstorage.file_source_declared.v1")]
public sealed record FileSourceDeclaredIntegrationEvent : IntegrationEvent
{
    public required Guid FileId { get; init; }
    public required string SourceService { get; init; }
    public required string SourceResourceType { get; init; }
    public required Guid SourceResourceId { get; init; }
    public required string SourceRole { get; init; }
    public Guid? RelatedCustomerId { get; init; }
}

/// <summary>
/// CloudStorage pregunta de quién son archivos de la oficina que nadie declaró. Cada dueño publica
/// <see cref="FileSourceDeclaredIntegrationEvent"/> solo por los suyos e ignora el resto. Idempotente.
/// </summary>
[MessageIdentity("cloudstorage.file_sources_claim_requested.v1")]
public sealed record FileSourcesClaimRequestedIntegrationEvent : IntegrationEvent
{
    /// <summary>Máximo de ids por mensaje.</summary>
    public const int MaxFileIds = 500;

    public required IReadOnlyList<Guid> FileIds { get; init; }
}

/// <summary>
/// X-5 — un archivo cuya eliminación pide un servicio (punto a punto, cola
/// <c>cloudstorage-file-deletions</c>). El dueño esperado es el ACTUAL del archivo
/// (<see cref="ExpectedOwnerType"/>/<see cref="ExpectedOwnerId"/>); si no coincide, CloudStorage
/// salta publicando <see cref="FileDeletionSkippedIntegrationEvent"/>. Nunca lleva bytes.
/// </summary>
public sealed record FileDeletionTarget
{
    public required Guid FileId { get; init; }

    /// <summary>Dueño actual esperado. Debe matchear el enum OwnerType de CloudStorage.Domain.</summary>
    public required string ExpectedOwnerType { get; init; }
    public required Guid ExpectedOwnerId { get; init; }

    /// <summary>Debe matchear el enum FolderType de CloudStorage.Domain (siempre "ClientForms" en X-5).</summary>
    public required string ExpectedFolderType { get; init; }
}

/// <summary>
/// X-5 — comando de retención hacia CloudStorage. Sin <c>CustomerId</c> y sin bytes: solo
/// <see cref="FileDeletionTarget.FileId"/> con el contexto de propiedad para verificar antes de borrar.
/// </summary>
[MessageIdentity("BuildingBlocks.Messaging.CloudStorageIntegrationEvents.FilesDeletionRequestedIntegrationEvent")]
public sealed record FilesDeletionRequestedIntegrationEvent : IntegrationEvent
{
    /// <summary>Servicio origen, p. ej. "tasks.client_forms".</summary>
    public required string SourceService { get; init; }

    /// <summary>Referencia del origen (el FormRequestId en X-5).</summary>
    public required Guid SourceReferenceId { get; init; }

    /// <summary>Motivo del borrado, p. ej. "retention".</summary>
    public required string Reason { get; init; }
    public required IReadOnlyList<FileDeletionTarget> Files { get; init; }
}

/// <summary>
/// X-5 — CloudStorage salta un archivo del lote de borrado (no coincide dueño/carpeta/tenant,
/// legal hold o ya no existe). El servicio origen reintenta en la corrida siguiente con el dueño nuevo.
/// </summary>
[MessageIdentity("BuildingBlocks.Messaging.CloudStorageIntegrationEvents.FileDeletionSkippedIntegrationEvent")]
public sealed record FileDeletionSkippedIntegrationEvent : IntegrationEvent
{
    public required Guid FileId { get; init; }
    public required string Reason { get; init; }
}

/// <summary>
/// Una conexión de nube de la oficina (Drive/OneDrive/Dropbox) quedó ligada a un empleado retirado (su
/// cuenta, o la autorizó él). CloudStorage NO la revoca: la marca para revisión y deja el canal al
/// consumidor, que avisa a quienes tengan <see cref="AudiencePermission"/>. Resolverla = reconectar con
/// una cuenta de la oficina o desconectarla.
/// </summary>
[MessageIdentity(
    "BuildingBlocks.Messaging.CloudStorageIntegrationEvents.CloudConnectionReviewRequiredIntegrationEvent"
)]
public sealed record CloudConnectionReviewRequiredIntegrationEvent : IntegrationEvent
{
    public required Guid ConnectionId { get; init; }

    /// <summary>"google-drive", "onedrive" o "dropbox".</summary>
    public required string Provider { get; init; }
    public required string AccountEmail { get; init; }

    /// <summary>"AccountOfOffboardedUser" o "ConnectedByOffboardedUser".</summary>
    public required string Reason { get; init; }
    public required Guid OffboardedUserId { get; init; }

    /// <summary>Permiso de la audiencia a avisar (administración del almacenamiento).</summary>
    public required string AudiencePermission { get; init; }
    public required DateTime FlaggedAtUtc { get; init; }
}
