// F2: SignatureRequestStatus.Ready está obsoleto pero la lógica lo tolera para filas históricas
// (ver anotación [Obsolete] en el enum). Silenciamos CS0618 en el archivo entero porque esa
// tolerancia es intencional en cada mutación y en los predicados "pre-envío".
#pragma warning disable CS0618
using BuildingBlocks.Domain;
using BuildingBlocks.Results;
using BuildingBlocks.TimeZones;
using TaxVision.Signature.Domain.Platform;
using TaxVision.Signature.Domain.Requests.ValueObjects;
using TaxVision.Signature.Domain.Settings;

namespace TaxVision.Signature.Domain.Requests;

/// <summary>
/// Aggregate root del proceso de firma electrónica. Encapsula:
/// <list type="bullet">
///   <item>Metadata de la solicitud (título, categoría, expiración, canales permitidos).</item>
///   <item>Referencia al documento original en CloudStorage (<c>OriginalFileId</c>).</item>
///   <item>Los firmantes y sus campos.</item>
///   <item>El ciclo de vida (<see cref="SignatureRequestStatus"/>).</item>
///   <item>El <c>RevocationEpoch</c> que invalida masivamente tokens públicos vigentes.</item>
/// </list>
///
/// <para>
/// Reglas de encapsulamiento: los <see cref="Signer"/>s y <see cref="SignatureField"/>s
/// sólo se crean/mutan a través de métodos del root. Nada expone <c>List&lt;T&gt;</c>
/// mutable — sólo <c>IReadOnlyList&lt;T&gt;</c>.
/// </para>
///
/// <para>
/// Ninguna transición usa un <c>Update(patch)</c> genérico; cada mutación tiene su método
/// explícito con su regla concreta. Cada método privado tiene un propósito único.
/// </para>
/// </summary>
public sealed class SignatureRequest : AggregateRoot, IHasOwner
{
    public const int MinTitleLength = 3;
    public const int MaxTitleLength = 300;
    public const int MaxDescriptionLength = 2000;

    /// <summary>Máximo del nombre de categoría (sistema o custom del tenant). Guardado como texto congelado.</summary>
    public const int MaxCategoryLength = 64;
    public const int MinSigners = 1;

    public const int MinReminderIntervalHours = 1;
    public const int MaxReminderIntervalHours = 720; // 30 días

    /// <summary>Tope de seguridad de reminders por solicitud (anti-runaway). La expiración los corta antes.</summary>
    private readonly List<Signer> _signers = [];
    private readonly List<PreparerField> _preparerFields = [];
    private readonly List<RequestDocument> _documents = [];
    private readonly List<CustomerFileCopy> _customerCopies = [];

    private SignatureRequest() { }

    [UserReference(
        UserReferenceKind.ActiveWork,
        HandledBy = "SignatureRequestsUserOffboardedConsumer",
        Note = "Sin enviar: al sucesor o se descarta; lo enviado conserva el autor."
    )]
    public Guid CreatedByUserId { get; private set; }
    public string Title { get; private set; } = default!;
    public string? Description { get; private set; }

    /// <summary>Nombre de la categoría (de sistema o custom del tenant) congelado como texto en la solicitud.</summary>
    public string Category { get; private set; } = default!;
    public SignatureRequestStatus Status { get; private set; }

    /// <summary>P-18: correlación con el origen (otro servicio) que pidió esta firma. Nulo si la creó el staff.</summary>
    public ExternalReference? ExternalReference { get; private set; }

    /// <summary>ID público de la solicitud; <c>null</c> en las creadas antes de existir.</summary>
    public RequestReference? PublicReference { get; private set; }

    /// <summary>El ID público o, en las antiguas, la referencia corta que ya mostraba su certificado.</summary>
    public string DisplayReference => PublicReference?.Value ?? RequestReference.LegacyFor(Id);

    public Guid? CertificateFileId { get; private set; }

    public bool RequiresSequentialSigning { get; private set; }
    public bool RequiresConsent { get; private set; }
    public bool GenerateCertificate { get; private set; }
    public CertificateGenerationMode CertificateGenerationMode { get; private set; } =
        CertificateGenerationMode.SingleForRequest;

    /// <summary>
    /// F7 — entrega del PDF final SELLADO (todas las firmas + PAdES) a los firmantes al completar.
    /// Default <c>false</c>: el preparador decide explícitamente si lo manda. Editable hasta `InProgress`.
    /// </summary>
    public bool SendSealedDocumentToSigners { get; private set; }

    /// <summary>
    /// Certificate of Completion a los firmantes al completar. Default <c>false</c>.
    /// Requiere <see cref="GenerateCertificate"/>. Editable hasta `InProgress`.
    /// </summary>
    public bool SendCertificateToSigners { get; private set; }

    /// <summary>
    /// F7 — copia inmediata al firmar: cada firmante incluido en <see cref="PartialCopyAudience"/>
    /// recibe un PDF con sus firmas estampadas (sin PAdES, con watermark de "en progreso"). Default
    /// <c>false</c>. Independiente del documento sellado final.
    /// </summary>
    public bool SendPartialCopyOnEachSignature { get; private set; }

    /// <summary>
    /// A quién le llega la copia parcial. Siempre no-nulo; cuando el flag está OFF se mantiene
    /// como <c>All</c> para que el aggregate nunca tenga null-check.
    /// </summary>
    public PartialCopyAudience PartialCopyAudience { get; private set; } = PartialCopyAudience.All();

    /// <summary>
    /// Hash del Practitioner PIN. Cuando != <c>null</c> el firmante debe superar el
    /// reto de PIN (<see cref="VerifySignerWithPin"/>) antes de <see cref="MarkSignerSigned"/>.
    /// El valor en claro nunca vive en el dominio — sólo el hash producido por Infrastructure.
    /// </summary>
    public string? PractitionerPinHash { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid? PractitionerPinSetByUserId { get; private set; }
    public DateTime? PractitionerPinSetAtUtc { get; private set; }

    /// <summary>Deriva del hash: <c>true</c> si el flujo público exige verificación por PIN antes de firmar.</summary>
    public bool RequiresPractitionerPin => PractitionerPinHash is not null;

    /// <summary>
    /// Identidad del preparer que aparece en el documento (opcional). Cuando != <c>null</c>
    /// el preparer debe firmar internamente vía <see cref="MarkPreparerSigned"/> — no usa
    /// token público. La firma del preparer no cuenta hacia <c>AllSignersHaveSigned</c>;
    /// vive en un canal paralelo, específico de los formularios que la requieren (Form 8879).
    /// </summary>
    public PreparerInfo? Preparer { get; private set; }

    [UserReference(UserReferenceKind.Provenance, Note = "Firma del preparador: legal, nunca se toca.")]
    public Guid? PreparerSignedByUserId { get; private set; }
    public DateTime? PreparerSignedAtUtc { get; private set; }
    public bool IsPreparerSigned => PreparerSignedByUserId is not null;

    /// <summary>
    /// Snapshot inmutable del FileId de la firma reutilizable elegida para estampar por el preparador.
    /// Se congela al colocar/elegir (no un FK a SignatureProfile) para sobrevivir a renombrar/borrar el
    /// perfil antes del sellado, que ocurre al completarse (posiblemente días después).
    /// </summary>
    public Guid? PreparerSignatureFileId { get; private set; }

    /// <summary>Campos del preparador colocados sobre el documento (su firma se estampa al sellar).</summary>
    public IReadOnlyList<PreparerField> PreparerFields => _preparerFields.AsReadOnly();

    /// <summary>SP-19 (D-98): vida del enlace cuando la solicitud no trae la suya (30 días).</summary>
    public const int DefaultLinkLifetimeHours = 720;

    /// <summary>F7 — si <c>false</c> el enlace nunca expira: ExpiresAtUtc=null y los recordatorios no corren.</summary>
    public bool ExpirationEnabled { get; private set; } = true;

    /// <summary>Horas desde el envío. Null ⟺ ExpirationEnabled=false.</summary>
    public int? TokenExpirationHours { get; private set; }

    /// <summary>Null cuando ExpirationEnabled=false o antes de enviar.</summary>
    public DateTime? ExpiresAtUtc { get; private set; }

    /// <summary>Contador monotónico incremental. Invalidar todos los tokens vigentes = incrementar.</summary>
    public int RevocationEpoch { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }
    public DateTime? SentAtUtc { get; private set; }
    public DateTime? CompletedAtUtc { get; private set; }

    /// <summary>F3 — hora UTC a la que el job debe transicionar la solicitud a InProgress.</summary>
    public DateTime? ScheduledSendAtUtc { get; private set; }

    /// <summary>Zona de la oficina congelada al enviar (P8): el campo Date del firmado es la fecha civil en ella.</summary>
    public string? DisplayTimeZoneId { get; private set; }

    /// <summary>P20 (TZ07-H9): año local de un instante en la zona congelada; sin zona, el año UTC de antes.</summary>
    public int OfficeYearOf(DateTime instantUtc) =>
        CivilDate.Of(instantUtc, ResolvedTimeZone.Resolve(DisplayTimeZoneId)).Year;

    public DateTime? CanceledAtUtc { get; private set; }
    public DateTime? ExpiredAtUtc { get; private set; }
    public DateTime? RejectedAtUtc { get; private set; }
    public Guid? RejectedBySignerId { get; private set; }

    /// <summary>Control de concurrencia: dos escrituras desde lecturas viejas no se pisan.</summary>
    public byte[] RowVersion { get; private set; } = [];

    /// <summary>El sellado se dio por fallido; el job de reconciliación no lo reintenta hasta un reseal manual.</summary>
    public DateTime? SealingFailedAtUtc { get; private set; }

    /// <summary>Timestamp de la última tanda de reminders emitida por el scheduler.</summary>
    public DateTime? LastReminderSentAtUtc { get; private set; }

    /// <summary>Contador de reminders emitidos — cap útil para no spammear al firmante.</summary>
    public int RemindersSent { get; private set; }

    /// <summary>
    /// Si el scheduler debe recordar automáticamente a los firmantes pendientes de esta solicitud.
    /// Se resuelve al crear (override del preparador o default de tenant). Editable en Draft/Ready.
    /// </summary>
    public bool AutoRemindersEnabled { get; private set; } = true;

    /// <summary>Cada cuántas horas se recuerda mientras haya firmantes pendientes (dinámico).</summary>
    public int ReminderIntervalHours { get; private set; } = MinReminderIntervalHours;

    /// <summary>Legal hold activo — el PurgeScheduler NO purga la solicitud mientras esté en <c>true</c>.</summary>
    public bool LegalHold { get; private set; }

    /// <summary>Motivo textual (subpoena #, ticket legal) del hold. Solo se lee por el staff con permiso RequestRead.</summary>
    public string? LegalHoldReason { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid? LegalHoldPlacedByUserId { get; private set; }
    public DateTime? LegalHoldPlacedAtUtc { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid? LegalHoldLiftedByUserId { get; private set; }
    public DateTime? LegalHoldLiftedAtUtc { get; private set; }

    private static readonly Error TypedNameMismatch = new(
        "Signature.Public.TypedNameMismatch",
        "Typed name must match the signer full name."
    );

    public IReadOnlyList<Signer> Signers => _signers.AsReadOnly();
    public IReadOnlyList<RequestDocument> Documents => _documents.AsReadOnly();

    /// <summary>Cliente de la solicitud: el del primer firmante mapeado (por orden); null si ninguno es cliente.</summary>
    public Guid? PrimaryCustomerId =>
        _signers
            .OrderBy(signer => signer.Order)
            .Select(signer => signer.MappedCustomerId)
            .FirstOrDefault(id => id is not null);

    /// <summary>Copias de los archivos finales en el portal de cada cliente firmante (solo con varios clientes).</summary>
    public IReadOnlyList<CustomerFileCopy> CustomerCopies => _customerCopies.AsReadOnly();

    // Puente de compilación durante la migración F8. No forma parte del modelo EF y se elimina
    // cuando todos los callers de T3-T6 consuman Documents de manera explícita.
    [Obsolete("Use Documents and select an explicit document.")]
    public Guid OriginalFileId => _documents.Count == 1 ? _documents[0].OriginalFileId : Guid.Empty;

    [Obsolete("Use Documents and select an explicit document.")]
    public DocumentHash? DocumentHashPre => _documents.Count == 1 ? _documents[0].DocumentHashPre : null;

    [Obsolete("Use Documents and select an explicit document.")]
    public Guid? SealedFileId => _documents.Count == 1 ? _documents[0].SealedFileId : null;

    [Obsolete("Use Documents and select an explicit document.")]
    public DocumentHash? DocumentHashPost => _documents.Count == 1 ? _documents[0].DocumentHashPost : null;

    // ------------------------------------------------------------------
    // Factory
    // ------------------------------------------------------------------

    public static Result<SignatureRequest> CreateDraft(
        SignatureLimits limits,
        Guid tenantId,
        Guid createdByUserId,
        string title,
        string? description,
        string category,
        int tokenExpirationHours,
        bool requiresSequentialSigning,
        bool requiresConsent,
        bool generateCertificate,
        bool sendSealedDocumentToSigners = false,
        bool sendCertificateToSigners = false,
        bool autoRemindersEnabled = true,
        int reminderIntervalHours = 48,
        bool expirationEnabled = true,
        bool sendPartialCopyOnEachSignature = false,
        PartialCopyAudience? partialCopyAudience = null,
        CertificateGenerationMode certificateGenerationMode = CertificateGenerationMode.SingleForRequest
    )
    {
        var baseValidation = ValidateFactoryInputs(
            tenantId,
            createdByUserId,
            title,
            description,
            tokenExpirationHours,
            limits
        );
        if (baseValidation.IsFailure)
            return Result.Failure<SignatureRequest>(baseValidation.Error);

        var categoryCheck = ValidateCategory(category);
        if (categoryCheck.IsFailure)
            return Result.Failure<SignatureRequest>(categoryCheck.Error);

        // F7 — audiencia obligatoria si el flag está ON; con el flag OFF ignoramos lo que venga.
        if (sendPartialCopyOnEachSignature && partialCopyAudience is null)
            return Result.Failure<SignatureRequest>(
                new Error(
                    "Signature.Request.PartialCopyRequiresAudience",
                    "Partial copy delivery requires an audience."
                )
            );

        var now = DateTime.UtcNow;
        var request = new SignatureRequest
        {
            Id = Guid.NewGuid(),
            PublicReference = RequestReference.New(),
            CreatedByUserId = createdByUserId,
            Title = title.Trim(),
            Description = NormalizeDescription(description),
            Category = category.Trim(),
            Status = SignatureRequestStatus.Draft,
            // SP-19 (D-98): el enlace siempre vence; un "never expires" que llegue se ignora.
            ExpirationEnabled = true,
            TokenExpirationHours = tokenExpirationHours,
            // Provisional: Send lo recalcula desde la fecha de envío.
            ExpiresAtUtc = now.AddHours(tokenExpirationHours),
            RequiresSequentialSigning = requiresSequentialSigning,
            RequiresConsent = requiresConsent,
            GenerateCertificate = generateCertificate,
            CertificateGenerationMode = certificateGenerationMode,
            SendSealedDocumentToSigners = sendSealedDocumentToSigners,
            SendCertificateToSigners = sendCertificateToSigners && generateCertificate,
            SendPartialCopyOnEachSignature = sendPartialCopyOnEachSignature,
            PartialCopyAudience = sendPartialCopyOnEachSignature ? partialCopyAudience! : PartialCopyAudience.All(),
            AutoRemindersEnabled = autoRemindersEnabled,
            ReminderIntervalHours = Math.Clamp(
                reminderIntervalHours,
                MinReminderIntervalHours,
                MaxReminderIntervalHours
            ),
            RevocationEpoch = 0,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
        };
        request.SetTenant(tenantId);
        return Result.Success(request);
    }

    /// <summary>P-18: fija la correlación de negocio con el origen (idempotente: no se re-sobrescribe).</summary>
    public void AttachExternalReference(ExternalReference reference) => ExternalReference ??= reference;

    [Obsolete("Create the request first and add documents explicitly.")]
    public static Result<SignatureRequest> CreateDraft(
        SignatureLimits limits,
        Guid tenantId,
        Guid createdByUserId,
        string title,
        string? description,
        string category,
        Guid originalFileId,
        int tokenExpirationHours,
        bool requiresSequentialSigning,
        bool requiresConsent,
        bool generateCertificate,
        bool sendSealedDocumentToSigners = false,
        bool sendCertificateToSigners = false,
        bool autoRemindersEnabled = true,
        int reminderIntervalHours = 48,
        bool expirationEnabled = true,
        bool sendPartialCopyOnEachSignature = false,
        PartialCopyAudience? partialCopyAudience = null,
        CertificateGenerationMode certificateGenerationMode = CertificateGenerationMode.SingleForRequest
    )
    {
        if (originalFileId == Guid.Empty)
            return Result.Failure<SignatureRequest>(
                new Error("Signature.Request.OriginalFile", "OriginalFileId is required.")
            );

        var requestResult = CreateDraft(
            limits,
            tenantId,
            createdByUserId,
            title,
            description,
            category,
            tokenExpirationHours,
            requiresSequentialSigning,
            requiresConsent,
            generateCertificate,
            sendSealedDocumentToSigners,
            sendCertificateToSigners,
            autoRemindersEnabled,
            reminderIntervalHours,
            expirationEnabled,
            sendPartialCopyOnEachSignature,
            partialCopyAudience,
            certificateGenerationMode
        );
        if (requestResult.IsFailure)
            return requestResult;

        var documentResult = requestResult.Value.AddDocument(limits, originalFileId, title);
        return documentResult.IsFailure ? Result.Failure<SignatureRequest>(documentResult.Error) : requestResult;
    }

    // ------------------------------------------------------------------
    // Documents
    // ------------------------------------------------------------------

    public Result<RequestDocument> AddDocument(
        SignatureLimits limits,
        Guid fileId,
        string title,
        string? note = null,
        int? pageCount = null,
        FooterMode? footerMode = null
    )
    {
        var editable = EnsureCanBeEdited();
        if (editable.IsFailure)
            return Result.Failure<RequestDocument>(editable.Error);
        var countCheck = limits.CheckDocumentCount(_documents.Count + 1);
        if (countCheck.IsFailure)
            return Result.Failure<RequestDocument>(countCheck.Error);
        if (_documents.Any(document => document.OriginalFileId == fileId))
            return Result.Failure<RequestDocument>(
                new Error("Signature.Request.DuplicateDocument", "This file is already part of the request.")
            );

        var result = RequestDocument.Create(
            TenantId,
            Id,
            NextDocumentOrder(),
            title,
            fileId,
            note,
            pageCount,
            footerMode
        );
        if (result.IsFailure)
            return result;

        _documents.Add(result.Value);
        Touch();
        return result;
    }

    public Result RemoveDocument(Guid documentId)
    {
        var editable = EnsureCanBeEdited();
        if (editable.IsFailure)
            return editable;

        var document = FindDocumentOrNull(documentId);
        if (document is null)
            return Result.Failure(
                new Error("Signature.Request.DocumentMissing", "Document not found in this request.")
            );

        foreach (var signer in _signers)
        {
            signer.RemoveFieldsForDocument(documentId);
            signer.RemoveDocumentView(documentId);
            signer.RemoveDocumentCompletion(documentId);
        }
        _preparerFields.RemoveAll(field => field.DocumentId == documentId);
        _documents.Remove(document);
        NormalizeDocumentOrder();
        Touch();
        return Result.Success();
    }

    public Result ReorderDocuments(IReadOnlyList<Guid> orderedDocumentIds)
    {
        var editable = EnsureCanBeEdited();
        if (editable.IsFailure)
            return editable;
        ArgumentNullException.ThrowIfNull(orderedDocumentIds);
        if (orderedDocumentIds.Count != _documents.Count || orderedDocumentIds.Distinct().Count() != _documents.Count)
            return Result.Failure(
                new Error(
                    "Signature.Request.DocumentReorderMismatch",
                    "The provided order does not match the current document collection."
                )
            );

        var lookup = _documents.ToDictionary(document => document.Id);
        var reordered = new List<RequestDocument>(_documents.Count);
        for (var index = 0; index < orderedDocumentIds.Count; index++)
        {
            if (!lookup.TryGetValue(orderedDocumentIds[index], out var document))
                return Result.Failure(
                    new Error("Signature.Request.DocumentReorderUnknown", "Unknown document id in the requested order.")
                );

            var result = document.Reorder(index + 1);
            if (result.IsFailure)
                return result;
            reordered.Add(document);
        }

        _documents.Clear();
        _documents.AddRange(reordered);
        Touch();
        return Result.Success();
    }

    /// <summary>
    /// F9 — Reemplaza el PDF original de un documento del borrador. Si el nuevo PDF tiene distinto
    /// número de páginas que el anterior, invalida los campos (SignatureFields + PreparerFields) de
    /// ese documento porque las coordenadas normalizadas dejan de ser válidas. Devuelve en el result
    /// la cantidad de campos invalidados para que el caller pueda avisar al usuario.
    /// Si cualquiera de los dos page counts es `null` (dato ausente) no se invalida — el caller
    /// debería pasar siempre el conteo del preflight para que la regla aplique.
    /// </summary>
    public Result<DocumentReplaceOutcome> ReplaceDocumentFile(Guid documentId, Guid newFileId, int? newPageCount)
    {
        var editable = EnsureCanBeEdited();
        if (editable.IsFailure)
            return Result.Failure<DocumentReplaceOutcome>(editable.Error);
        var document = FindDocumentOrNull(documentId);
        if (document is null)
            return Result.Failure<DocumentReplaceOutcome>(
                new Error("Signature.Request.DocumentMissing", "Document not found in this request.")
            );
        if (_documents.Any(candidate => candidate.Id != documentId && candidate.OriginalFileId == newFileId))
            return Result.Failure<DocumentReplaceOutcome>(
                new Error("Signature.Request.DuplicateDocument", "This file is already part of the request.")
            );

        var oldFileId = document.OriginalFileId;
        var oldPageCount = document.PageCount;
        if (oldFileId == newFileId && oldPageCount == newPageCount)
            return Result.Success(new DocumentReplaceOutcome(oldFileId, newFileId, oldPageCount, newPageCount, 0));

        var replace = document.ReplaceOriginalFile(newFileId, newPageCount);
        if (replace.IsFailure)
            return Result.Failure<DocumentReplaceOutcome>(replace.Error);

        var pageCountKnown = oldPageCount is not null && newPageCount is not null;
        var pageCountChanged = pageCountKnown && oldPageCount != newPageCount;
        var fieldsInvalidated = 0;
        if (pageCountChanged)
        {
            foreach (var signer in _signers)
                fieldsInvalidated += signer.RemoveFieldsForDocument(documentId);
            fieldsInvalidated += _preparerFields.RemoveAll(field => field.DocumentId == documentId);
        }

        Touch();
        return Result.Success(
            new DocumentReplaceOutcome(oldFileId, newFileId, oldPageCount, newPageCount, fieldsInvalidated)
        );
    }

    /// <summary>
    /// Pie elegido para un documento (<c>null</c> = heredar). Solo antes de enviar: después queda fijo, y lo que
    /// cuenta al sellar es el modo resuelto en ese momento.
    /// </summary>
    public Result SetDocumentFooterMode(Guid documentId, FooterMode? footerMode)
    {
        if (Status is not (SignatureRequestStatus.Draft or SignatureRequestStatus.Ready))
            return Result.Failure(
                new Error(
                    "Signature.Document.FooterModeLocked",
                    "The page footer can only be changed before the request is sent."
                )
            );

        var document = FindDocumentOrNull(documentId);
        if (document is null)
            return Result.Failure(
                new Error("Signature.Request.DocumentMissing", "Document not found in this request.")
            );
        if (document.FooterMode == footerMode)
            return Result.Success();

        document.SetFooterMode(footerMode);
        Touch();
        return Result.Success();
    }

    public Result RenameDocument(Guid documentId, string title)
    {
        var editable = EnsureCanBeEdited();
        if (editable.IsFailure)
            return editable;

        var document = FindDocumentOrNull(documentId);
        if (document is null)
            return Result.Failure(
                new Error("Signature.Request.DocumentMissing", "Document not found in this request.")
            );

        var result = document.Rename(title);
        if (result.IsSuccess)
            Touch();
        return result;
    }

    /// <summary>
    /// El servidor revisó el PDF original y lo aceptó: queda con su hash y el número de páginas real. Solo
    /// así un documento cuenta como listo para enviar.
    /// </summary>
    public Result AttachVerifiedDocument(Guid documentId, VerifiedDocument verified)
    {
        ArgumentNullException.ThrowIfNull(verified);
        var document = FindDraftDocument(documentId);
        if (document.IsFailure)
            return document;

        var result = document.Value.MarkVerified(verified);
        if (result.IsSuccess)
            Touch();
        return result;
    }

    /// <summary>El servidor rechazó el PDF original: no se puede enviar hasta reemplazarlo.</summary>
    public Result RejectDocument(Guid documentId, DocumentRejection rejection)
    {
        ArgumentNullException.ThrowIfNull(rejection);
        var document = FindDraftDocument(documentId);
        if (document.IsFailure)
            return document;

        var result = document.Value.MarkRejected(rejection);
        if (result.IsSuccess)
            Touch();
        return result;
    }

    private Result<RequestDocument> FindDraftDocument(Guid documentId)
    {
        if (Status != SignatureRequestStatus.Draft)
            return Result.Failure<RequestDocument>(
                new Error("Signature.Request.NotDraft", "Only a Draft request can verify its documents.")
            );

        var document = FindDocumentOrNull(documentId);
        return document is null
            ? Result.Failure<RequestDocument>(
                new Error("Signature.Request.DocumentMissing", "Document not found in this request.")
            )
            : Result.Success(document);
    }

    public Result MarkDocumentSealed(
        Guid documentId,
        Guid sealedFileId,
        DocumentHash hashPost,
        DateTime nowUtc,
        SealLevel? sealLevel = null,
        FooterMode? appliedFooterMode = null,
        int? footerSkippedPages = null
    )
    {
        ArgumentNullException.ThrowIfNull(hashPost);
        var document = FindDocumentOrNull(documentId);
        if (document is null)
            return Result.Failure(
                new Error("Signature.Request.DocumentMissing", "Document not found in this request.")
            );

        if (!IsDocumentReadyForSealing(documentId))
            return Result.Failure(
                new Error(
                    "Signature.Request.DocumentNotReady",
                    "A document can only be sealed after all of its participating signers complete it."
                )
            );

        var result = document.MarkSealed(
            sealedFileId,
            hashPost,
            nowUtc,
            sealLevel,
            appliedFooterMode,
            footerSkippedPages
        );
        if (result.IsSuccess)
            Touch();
        return result;
    }

    public bool AllDocumentsSealed() =>
        _documents.Count > 0
        && _documents.All(document =>
            document.SealedFileId is not null
            && document.DocumentHashPost is not null
            && document.SealedAtUtc is not null
        );

    // ------------------------------------------------------------------
    // Edición de metadata del borrador (solo Draft/Ready)
    // ------------------------------------------------------------------

    /// <summary>
    /// Edita la metadata del borrador: título, descripción, categoría y horas de expiración del token.
    /// Solo en Draft/Ready. Las horas actualizan la expiración provisional; Send la recalcula desde el envío.
    /// </summary>
    public Result UpdateMetadata(
        SignatureLimits limits,
        string title,
        string? description,
        string category,
        int tokenExpirationHours
    )
    {
        var editable = EnsureCanBeEdited();
        if (editable.IsFailure)
            return editable;

        if (string.IsNullOrWhiteSpace(title))
            return Result.Failure(new Error("Signature.Request.Title", "Title is required."));

        var trimmedTitle = title.Trim();
        if (trimmedTitle.Length is < MinTitleLength or > MaxTitleLength)
            return Result.Failure(
                new Error(
                    "Signature.Request.Title",
                    $"Title must be between {MinTitleLength} and {MaxTitleLength} characters."
                )
            );

        if (description is not null && description.Length > MaxDescriptionLength)
            return Result.Failure(
                new Error(
                    "Signature.Request.Description",
                    $"Description cannot exceed {MaxDescriptionLength} characters."
                )
            );

        var hoursCheck = limits.CheckTokenHours(tokenExpirationHours);
        if (hoursCheck.IsFailure)
            return hoursCheck;

        var categoryCheck = ValidateCategory(category);
        if (categoryCheck.IsFailure)
            return categoryCheck;

        Title = trimmedTitle;
        Description = NormalizeDescription(description);
        Category = category.Trim();
        // F7 — solo tiene sentido reajustar las horas si la expiración está activa.
        if (ExpirationEnabled)
        {
            TokenExpirationHours = tokenExpirationHours;
            ExpiresAtUtc = DateTime.UtcNow.AddHours(tokenExpirationHours);
        }
        Touch();
        return Result.Success();
    }

    // ------------------------------------------------------------------
    // Entrega (P2) — qué se envía a los firmantes al completar
    // ------------------------------------------------------------------

    /// <summary>Activa/desactiva la entrega del PDF sellado final a los firmantes. Solo en Draft/Ready.</summary>
    public Result SetSealedDocumentDelivery(bool enabled)
    {
        if (Status is not (SignatureRequestStatus.Draft or SignatureRequestStatus.Ready))
            return Result.Failure(
                new Error("Signature.Request.NotEditable", "Delivery settings can only change while Draft or Ready.")
            );

        SendSealedDocumentToSigners = enabled;
        Touch();
        return Result.Success();
    }

    /// <summary>
    /// F7 — activa/desactiva la copia inmediata al firmar y fija su audiencia. OFF deja la
    /// audiencia como All (sin null-check aguas abajo). Editable mientras no esté Completed/Canceled.
    /// </summary>
    public Result SetSendPartialCopy(bool enabled, PartialCopyAudience? audience)
    {
        if (
            Status
            is SignatureRequestStatus.Completed
                or SignatureRequestStatus.Canceled
                or SignatureRequestStatus.Rejected
                or SignatureRequestStatus.Expired
        )
            return Result.Failure(
                new Error(
                    "Signature.Request.NotEditable",
                    "Partial copy settings can only change while the request is not finalized."
                )
            );

        if (enabled)
        {
            if (audience is null)
                return Result.Failure(
                    new Error(
                        "Signature.Request.PartialCopyRequiresAudience",
                        "Partial copy delivery requires an audience."
                    )
                );

            if (audience.Kind == PartialCopyAudienceKind.Specific)
            {
                var known = _signers.Select(s => s.Id).ToHashSet();
                var unknown = audience.SpecificSignerIds.Where(id => !known.Contains(id)).ToList();
                if (unknown.Count > 0)
                    return Result.Failure(
                        new Error(
                            "Signature.Request.PartialCopyAudienceInvalid",
                            $"Audience contains {unknown.Count} signer id(s) that don't belong to this request."
                        )
                    );
            }

            SendPartialCopyOnEachSignature = true;
            PartialCopyAudience = audience;
        }
        else
        {
            SendPartialCopyOnEachSignature = false;
            PartialCopyAudience = PartialCopyAudience.All();
        }

        Touch();
        return Result.Success();
    }

    /// <summary>
    /// F7 — activa la expiración del enlace con las horas dadas. Si la request ya está InProgress,
    /// recalcula ExpiresAtUtc desde SentAtUtc. Rechaza horas fuera de rango.
    /// </summary>
    public Result EnableExpiration(SignatureLimits limits, int tokenExpirationHours)
    {
        if (
            Status
            is SignatureRequestStatus.Completed
                or SignatureRequestStatus.Canceled
                or SignatureRequestStatus.Rejected
                or SignatureRequestStatus.Expired
        )
            return Result.Failure(
                new Error("Signature.Request.NotEditable", "Expiration cannot change on a finalized request.")
            );

        var hoursCheck = limits.CheckTokenHours(tokenExpirationHours);
        if (hoursCheck.IsFailure)
            return hoursCheck;

        ExpirationEnabled = true;
        TokenExpirationHours = tokenExpirationHours;
        // Si ya se envió, cuenta desde SentAtUtc; si sigue en borrador, desde ahora (provisional).
        var anchor = SentAtUtc ?? DateTime.UtcNow;
        ExpiresAtUtc = anchor.AddHours(tokenExpirationHours);
        Touch();
        return Result.Success();
    }

    /// <summary>SP-19 (D-98): un enlace de firma ya no puede quedar sin vencimiento.</summary>
    public Result DisableExpiration() =>
        Result.Failure(
            new Error("Signature.Request.ExpirationRequired", "Signing links always expire; choose how long they last.")
        );

    /// <summary>
    /// Activa/desactiva la entrega del certificado a los firmantes. Requiere que la request genere
    /// certificado (<see cref="GenerateCertificate"/>), pues sin él no hay nada que entregar. Solo Draft/Ready.
    /// </summary>
    public Result SetCertificateDelivery(bool enabled)
    {
        if (Status is not (SignatureRequestStatus.Draft or SignatureRequestStatus.Ready))
            return Result.Failure(
                new Error("Signature.Request.NotEditable", "Delivery settings can only change while Draft or Ready.")
            );

        if (enabled && !GenerateCertificate)
            return Result.Failure(
                new Error(
                    "Signature.Request.CertificateNotGenerated",
                    "Enable certificate generation before delivering it to signers."
                )
            );

        SendCertificateToSigners = enabled;
        Touch();
        return Result.Success();
    }

    public Result SetCertificateGenerationMode(CertificateGenerationMode mode)
    {
        var editable = EnsureCanBeEdited();
        if (editable.IsFailure)
            return editable;

        if (!Enum.IsDefined(mode))
            return Result.Failure(
                new Error("Signature.Request.CertificateGenerationMode", "Certificate generation mode is invalid.")
            );

        CertificateGenerationMode = mode;
        Touch();
        return Result.Success();
    }

    /// <summary>
    /// Configura los recordatorios automáticos a firmantes: on/off e intervalo (horas). Solo Draft/Ready.
    /// El intervalo se acota al rango válido.
    /// </summary>
    public Result SetReminderPolicy(bool enabled, int intervalHours)
    {
        if (Status is not (SignatureRequestStatus.Draft or SignatureRequestStatus.Ready))
            return Result.Failure(
                new Error("Signature.Request.NotEditable", "Reminder settings can only change while Draft or Ready.")
            );

        if (intervalHours is < MinReminderIntervalHours or > MaxReminderIntervalHours)
            return Result.Failure(
                new Error(
                    "Signature.Request.ReminderInterval",
                    $"Reminder interval must be between {MinReminderIntervalHours} and {MaxReminderIntervalHours} hours."
                )
            );

        AutoRemindersEnabled = enabled;
        ReminderIntervalHours = intervalHours;
        Touch();
        return Result.Success();
    }

    /// <summary>
    /// <c>true</c> si a esta solicitud le toca un recordatorio en <paramref name="now"/>: está InProgress,
    /// tiene reminders activos, no expiró, no superó el cap, y pasó el intervalo desde el último envío
    /// (o desde el envío inicial si aún no hubo ninguno). La regla vive en el dominio para poder testearla;
    /// la query del repositorio la refleja en SQL para no cargar toda la tabla.
    /// </summary>
    public bool IsReminderDue(DateTime now, int maxRemindersPerRequest)
    {
        if (Status != SignatureRequestStatus.InProgress || !AutoRemindersEnabled)
            return false;
        // F7 — sin expiración no hay deadline que recordar.
        if (!ExpirationEnabled || ExpiresAtUtc is not DateTime expiresAt)
            return false;
        if (now >= expiresAt || RemindersSent >= maxRemindersPerRequest)
            return false;

        var baseline = LastReminderSentAtUtc ?? SentAtUtc;
        if (baseline is null)
            return false;

        return baseline.Value.AddHours(ReminderIntervalHours) <= now;
    }

    // ------------------------------------------------------------------
    // Signers — cada operación con SU regla
    // ------------------------------------------------------------------

    public Result<Signer> AddSigner(
        SignatureLimits limits,
        SignerEmail email,
        SignerFullName fullName,
        Guid? mappedCustomerId,
        SignerPhoneNumber? phoneNumber = null,
        string? language = null,
        SignerVerificationMethod? requiredVerificationMethod = null
    )
    {
        var editable = EnsureCanBeEdited();
        if (editable.IsFailure)
            return Result.Failure<Signer>(editable.Error);

        var countCheck = limits.CheckSignerCount(_signers.Count + 1);
        if (countCheck.IsFailure)
            return Result.Failure<Signer>(countCheck.Error);

        var channelCheck = limits.CheckVerificationMethod(requiredVerificationMethod);
        if (channelCheck.IsFailure)
            return Result.Failure<Signer>(channelCheck.Error);

        if (EmailAlreadyPresent(email))
            return Result.Failure<Signer>(
                new Error("Signature.Request.DuplicateSignerEmail", "This email is already registered as a signer.")
            );

        var order = NextOrder();
        var signerResult = Signer.Create(
            Id,
            email,
            fullName,
            mappedCustomerId,
            order,
            phoneNumber,
            language,
            requiredVerificationMethod
        );
        if (signerResult.IsFailure)
            return signerResult;

        _signers.Add(signerResult.Value);
        Touch();
        return signerResult;
    }

    /// <summary>Actualiza el teléfono del firmante en <c>Draft</c>/<c>Ready</c>. Solo permitido antes de Send.</summary>
    public Result SetSignerPhoneNumber(Guid signerId, SignerPhoneNumber? phoneNumber)
    {
        var editable = EnsureCanBeEdited();
        if (editable.IsFailure)
            return editable;
        var signer = FindSignerOrNull(signerId);
        if (signer is null)
            return Result.Failure(new Error("Signature.Request.SignerMissing", "Signer not found in this request."));

        var result = signer.SetPhoneNumber(phoneNumber);
        if (result.IsFailure)
            return result;
        Touch();
        return Result.Success();
    }

    /// <summary>
    /// Fija (o quita con <c>null</c>) el método de verificación de identidad que el firmante
    /// debe completar antes de firmar. Solo permitido en <c>Draft</c>/<c>Ready</c> (antes de Send).
    /// </summary>
    public Result SetSignerRequiredVerificationMethod(
        SignatureLimits limits,
        Guid signerId,
        SignerVerificationMethod? method
    )
    {
        var editable = EnsureCanBeEdited();
        if (editable.IsFailure)
            return editable;
        var channelCheck = limits.CheckVerificationMethod(method);
        if (channelCheck.IsFailure)
            return channelCheck;
        var signer = FindSignerOrNull(signerId);
        if (signer is null)
            return Result.Failure(new Error("Signature.Request.SignerMissing", "Signer not found in this request."));

        var result = signer.SetRequiredVerificationMethod(method);
        if (result.IsFailure)
            return result;
        Touch();
        return Result.Success();
    }

    public Result RemoveSigner(Guid signerId)
    {
        var editable = EnsureCanBeEdited();
        if (editable.IsFailure)
            return editable;

        var signer = FindSignerOrNull(signerId);
        if (signer is null)
            return Result.Failure(new Error("Signature.Request.SignerMissing", "Signer not found in this request."));

        _signers.Remove(signer);
        NormalizeSignerOrder();
        Touch();
        return Result.Success();
    }

    public Result ReorderSigners(IReadOnlyList<Guid> orderedSignerIds)
    {
        ArgumentNullException.ThrowIfNull(orderedSignerIds);

        var editable = EnsureCanBeEdited();
        if (editable.IsFailure)
            return editable;

        if (orderedSignerIds.Count != _signers.Count)
            return Result.Failure(
                new Error(
                    "Signature.Request.ReorderMismatch",
                    "The provided order does not match the current signer count."
                )
            );

        var lookup = _signers.ToDictionary(s => s.Id);
        var applied = new List<Signer>(orderedSignerIds.Count);
        for (var i = 0; i < orderedSignerIds.Count; i++)
        {
            if (!lookup.TryGetValue(orderedSignerIds[i], out var signer))
                return Result.Failure(
                    new Error("Signature.Request.ReorderUnknownSigner", "Unknown signer id in the requested order.")
                );

            var reorderResult = signer.Reorder(i + 1);
            if (reorderResult.IsFailure)
                return reorderResult;

            applied.Add(signer);
        }

        _signers.Clear();
        _signers.AddRange(applied);
        Touch();
        return Result.Success();
    }

    // ------------------------------------------------------------------
    // Fields — placement por firmante
    // ------------------------------------------------------------------

    public Result<SignatureField> PlaceField(
        int maxFieldsPerSigner,
        Guid signerId,
        Guid documentId,
        SignatureFieldKind kind,
        FieldPosition position,
        string? label,
        bool isRequired,
        int? fontSizePt = null
    )
    {
        var editable = EnsureCanBeEdited();
        if (editable.IsFailure)
            return Result.Failure<SignatureField>(editable.Error);

        var signer = FindSignerOrNull(signerId);
        if (signer is null)
            return Result.Failure<SignatureField>(
                new Error("Signature.Request.SignerMissing", "Cannot place a field on an unknown signer.")
            );

        if (signer.Fields.Count >= maxFieldsPerSigner)
            return Result.Failure<SignatureField>(
                new Error("Signature.Request.TooManyFields", $"A signer can have at most {maxFieldsPerSigner} fields.")
            );

        if (FindDocumentOrNull(documentId) is null)
            return Result.Failure<SignatureField>(
                new Error("Signature.Request.DocumentMissing", "Cannot place a field on an unknown document.")
            );

        var fieldResult = SignatureField.Create(
            Id,
            signerId,
            documentId,
            kind,
            position,
            label,
            isRequired,
            fontSizePt
        );
        if (fieldResult.IsFailure)
            return fieldResult;

        var addResult = signer.AddField(fieldResult.Value);
        if (addResult.IsFailure)
            return Result.Failure<SignatureField>(addResult.Error);

        Touch();
        return fieldResult;
    }

    [Obsolete("Pass DocumentId explicitly for multi-document requests.")]
    public Result<SignatureField> PlaceField(
        int maxFieldsPerSigner,
        Guid signerId,
        SignatureFieldKind kind,
        FieldPosition position,
        string? label,
        bool isRequired
    ) =>
        _documents.Count == 1
            ? PlaceField(maxFieldsPerSigner, signerId, _documents[0].Id, kind, position, label, isRequired)
            : Result.Failure<SignatureField>(
                new Error("Signature.Request.DocumentRequired", "DocumentId is required for multi-document requests.")
            );

    public Result RemoveField(Guid signerId, Guid fieldId)
    {
        var editable = EnsureCanBeEdited();
        if (editable.IsFailure)
            return editable;

        var signer = FindSignerOrNull(signerId);
        if (signer is null)
            return Result.Failure(new Error("Signature.Request.SignerMissing", "Signer not found in this request."));

        var removeResult = signer.RemoveField(fieldId);
        if (removeResult.IsFailure)
            return removeResult;

        Touch();
        return Result.Success();
    }

    // ------------------------------------------------------------------
    // Preparer fields — placement del canal paralelo del preparador
    // ------------------------------------------------------------------

    /// <summary>Coloca un campo del preparador (solo Draft/Ready). Su firma se estampa al sellar.</summary>
    public Result<PreparerField> PlacePreparerField(
        Guid documentId,
        SignatureFieldKind kind,
        FieldPosition position,
        string? label
    )
    {
        var editable = EnsureCanBeEdited();
        if (editable.IsFailure)
            return Result.Failure<PreparerField>(editable.Error);

        if (FindDocumentOrNull(documentId) is null)
            return Result.Failure<PreparerField>(
                new Error("Signature.Request.DocumentMissing", "Cannot place a preparer field on an unknown document.")
            );

        var fieldResult = PreparerField.Create(Id, documentId, kind, position, label);
        if (fieldResult.IsFailure)
            return fieldResult;

        _preparerFields.Add(fieldResult.Value);
        Touch();
        return fieldResult;
    }

    [Obsolete("Pass DocumentId explicitly for multi-document requests.")]
    public Result<PreparerField> PlacePreparerField(SignatureFieldKind kind, FieldPosition position, string? label) =>
        _documents.Count == 1
            ? PlacePreparerField(_documents[0].Id, kind, position, label)
            : Result.Failure<PreparerField>(
                new Error("Signature.Request.DocumentRequired", "DocumentId is required for multi-document requests.")
            );

    public Result RemovePreparerField(Guid fieldId)
    {
        var editable = EnsureCanBeEdited();
        if (editable.IsFailure)
            return editable;

        var field = _preparerFields.Find(f => f.Id == fieldId);
        if (field is null)
            return Result.Failure(
                new Error("Signature.PreparerField.NotFound", "The preparer field does not exist in this request.")
            );

        _preparerFields.Remove(field);
        Touch();
        return Result.Success();
    }

    /// <summary>Congela qué firma reutilizable se estampará por el preparador (solo Draft/Ready).</summary>
    public Result SetPreparerSignature(Guid signatureFileId)
    {
        var editable = EnsureCanBeEdited();
        if (editable.IsFailure)
            return editable;

        if (signatureFileId == Guid.Empty)
            return Result.Failure(new Error("Signature.PreparerField.File", "A signature file is required."));

        PreparerSignatureFileId = signatureFileId;
        Touch();
        return Result.Success();
    }

    // ------------------------------------------------------------------
    // Progresión de estado
    // ------------------------------------------------------------------

    /// <summary>Draft con documento, firmantes y al menos un campo de firma. Vive derivado del estado.</summary>
    public bool IsReadyToSend =>
        Status == SignatureRequestStatus.Draft && ValidateDocumentsForSend().IsSuccess && _signers.Count >= MinSigners;

    /// <summary>Transiciona Draft/Scheduled → InProgress validando documento, firmantes y campos.</summary>
    public Result Send(DateTime sentAtUtc, string? displayTimeZoneId = null)
    {
        if (
            Status
            is not (SignatureRequestStatus.Draft or SignatureRequestStatus.Ready or SignatureRequestStatus.Scheduled)
        )
            return Result.Failure(new Error("Signature.Request.NotEditable", "Only an editable request can be sent."));

        if (_signers.Count < MinSigners)
            return Result.Failure(
                new Error("Signature.Request.NoSigners", "The request must have at least one signer.")
            );

        var documentValidation = ValidateDocumentsForSend();
        if (documentValidation.IsFailure)
            return documentValidation;

        Status = SignatureRequestStatus.InProgress;
        SentAtUtc = sentAtUtc;
        DisplayTimeZoneId = IanaTimeZone.TryNormalize(displayTimeZoneId, out var zone) ? zone : null;
        // Al enviar efectivamente la solicitud ya no "espera" por un reloj futuro: se limpia la fecha.
        ScheduledSendAtUtc = null;
        // SP-19 (D-98): un borrador viejo sin vencimiento sale con la vida por defecto.
        ExpirationEnabled = true;
        TokenExpirationHours ??= DefaultLinkLifetimeHours;
        ExpiresAtUtc = sentAtUtc.AddHours(TokenExpirationHours.Value);
        Touch();
        return Result.Success();
    }

    /// <summary>
    /// F3 — Programa el envío a una fecha/hora futura. Exige las mismas precondiciones que
    /// <see cref="Send"/>: hash + firmantes + ≥1 campo de firma. Timezone: la UI pasa UTC.
    /// </summary>
    public Result ScheduleSend(DateTime scheduledSendAtUtc, DateTime nowUtc)
    {
        // Draft (actual), Ready (histórico pre-F2, mismo significado editorial) y Scheduled
        // (re-programar). Cualquier otro estado no admite programación.
        if (
            Status
            is not (SignatureRequestStatus.Draft or SignatureRequestStatus.Ready or SignatureRequestStatus.Scheduled)
        )
            return Result.Failure(
                new Error(
                    "Signature.Request.NotSchedulable",
                    $"Only a draft or scheduled request can be scheduled (current status: {Status})."
                ).WithParams(("status", Status.ToString()))
            );

        if (scheduledSendAtUtc <= nowUtc)
            return Result.Failure(
                new Error("Signature.Request.ScheduleInPast", "The scheduled time must be in the future.")
            );

        if (_signers.Count < MinSigners)
            return Result.Failure(
                new Error("Signature.Request.NoSigners", "The request must have at least one signer.")
            );

        var documentValidation = ValidateDocumentsForSend();
        if (documentValidation.IsFailure)
            return documentValidation;

        Status = SignatureRequestStatus.Scheduled;
        ScheduledSendAtUtc = scheduledSendAtUtc;
        Touch();
        return Result.Success();
    }

    /// <summary>F3 — Cancela la programación de envío. Vuelve a Draft explícitamente.</summary>
    public Result CancelSchedule()
    {
        if (Status != SignatureRequestStatus.Scheduled)
            return Result.Failure(
                new Error(
                    "Signature.Request.NotScheduled",
                    $"Only a scheduled request can be unscheduled (current status: {Status})."
                )
            );

        Status = SignatureRequestStatus.Draft;
        ScheduledSendAtUtc = null;
        Touch();
        return Result.Success();
    }

    // ------------------------------------------------------------------
    // Preparer — identity + firma interna del staff (Form 8879, POA, etc.)
    // ------------------------------------------------------------------

    /// <summary>
    /// Asigna el preparer a la solicitud. Sólo permitido en <c>Draft</c> o <c>Ready</c>.
    /// Reasignar en <c>Draft/Ready</c> reinicia el estado de firma del preparer.
    /// </summary>
    public Result SetPreparer(PreparerInfo preparer)
    {
        ArgumentNullException.ThrowIfNull(preparer);
        var editable = EnsureCanBeEdited();
        if (editable.IsFailure)
            return editable;

        Preparer = preparer;
        PreparerSignedByUserId = null;
        PreparerSignedAtUtc = null;
        Touch();
        return Result.Success();
    }

    /// <summary>Quita el preparer asignado. Sólo permitido en <c>Draft</c> o <c>Ready</c>.</summary>
    public Result ClearPreparer()
    {
        var editable = EnsureCanBeEdited();
        if (editable.IsFailure)
            return editable;

        Preparer = null;
        PreparerSignedByUserId = null;
        PreparerSignedAtUtc = null;
        Touch();
        return Result.Success();
    }

    /// <summary>
    /// Quita la firma reutilizable congelada para el preparador (solo Draft/Ready). Al sellar, sus campos
    /// caen al sello tipográfico hasta que se elija otra. Lo usa el retiro cuando la imagen era del que se va.
    /// </summary>
    public Result ClearPreparerSignature()
    {
        var editable = EnsureCanBeEdited();
        if (editable.IsFailure)
            return editable;

        if (PreparerSignatureFileId is null)
            return Result.Success();

        PreparerSignatureFileId = null;
        Touch();
        return Result.Success();
    }

    /// <summary>
    /// Cambia el preparador de una solicitud ya enviada (o programada) mientras el preparador NO haya
    /// firmado y ningún documento esté sellado. La identidad (PTIN/EFIN, nombre) se re-estampa entera con la
    /// del nuevo y la firma reutilizable pasa a <paramref name="signatureFileId"/> (null = sello tipográfico):
    /// nunca se estampa la imagen de una persona bajo el nombre de otra. Mismo usuario → no-op.
    /// </summary>
    public Result ChangePreparer(PreparerInfo newPreparer, Guid? signatureFileId)
    {
        ArgumentNullException.ThrowIfNull(newPreparer);

        if (newPreparer.UserId is not { } newUserId)
            return Result.Failure(new Error("Signature.Request.PreparerUser", "PreparerUserId is required."));

        var allowed = CanChangePreparer(newUserId);
        if (allowed.IsFailure)
            return allowed;

        if (Preparer!.UserId == newUserId)
            return Result.Success();

        Preparer = newPreparer;
        PreparerSignatureFileId = signatureFileId;
        Touch();
        return Result.Success();
    }

    /// <summary>
    /// Reglas de <see cref="ChangePreparer"/> sin mutar nada: el handler las comprueba ANTES de escribir la
    /// auditoría, para no dejar un evento de cambio en la cadena si el cambio no procede.
    /// </summary>
    public Result CanChangePreparer(Guid newPreparerUserId)
    {
        if (newPreparerUserId == Guid.Empty)
            return Result.Failure(new Error("Signature.Request.PreparerUser", "PreparerUserId is required."));

        if (Status is not (SignatureRequestStatus.InProgress or SignatureRequestStatus.Scheduled))
            return Result.Failure(
                new Error(
                    "Signature.Request.PreparerChangeStatus",
                    "The preparer can only be changed on a request that was sent and is still waiting for signatures."
                )
            );

        if (Preparer is null)
            return Result.Failure(
                new Error("Signature.Request.NoPreparer", "This request does not have a preparer assigned.")
            );

        if (IsPreparerSigned)
            return Result.Failure(
                new Error(
                    "Signature.Request.PreparerAlreadySigned",
                    "The preparer already signed this request, so the preparer can no longer be changed."
                )
            );

        // Un documento sellado ya lleva estampado al preparador actual (nombre + firma): cambiarlo dejaría
        // el sellado y la solicitud contando historias distintas.
        if (_documents.Any(document => document.SealedFileId is not null))
            return Result.Failure(
                new Error(
                    "Signature.Request.PreparerStampApplied",
                    "A document of this request was already sealed with the current preparer, so the preparer can no longer be changed."
                )
            );

        return Result.Success();
    }

    /// <summary>
    /// Pasa la autoría de una solicitud SIN ENVIAR (Draft/Ready/Scheduled) a otro usuario — p. ej. el
    /// sucesor de un empleado retirado. Lo enviado nunca cambia de autor (procedencia). Mismo usuario → no-op.
    /// </summary>
    public Result ReassignAuthor(Guid newUserId)
    {
        if (newUserId == Guid.Empty)
            return Result.Failure(new Error("Signature.Request.CreatedBy", "CreatedByUserId is required."));

        if (
            Status
            is not (SignatureRequestStatus.Draft or SignatureRequestStatus.Ready or SignatureRequestStatus.Scheduled)
        )
            return Result.Failure(
                new Error(
                    "Signature.Request.AuthorLocked",
                    "Only an unsent request can change its author; sent requests keep who created them."
                )
            );

        if (CreatedByUserId == newUserId)
            return Result.Success();

        CreatedByUserId = newUserId;
        Touch();
        return Result.Success();
    }

    /// <summary>
    /// Registra la firma interna del preparer con las credenciales del usuario staff
    /// autenticado. No requiere token público. Idempotente cuando ya está firmado por
    /// el mismo usuario. Se permite sólo cuando la solicitud está <c>InProgress</c> o
    /// <c>Completed</c> — típicamente el preparer firma tras aprobar el taxpayer.
    /// </summary>
    public Result MarkPreparerSigned(
        Guid preparerUserIdFromCaller,
        DateTime signedAtUtc,
        string? clientIp,
        string? userAgent
    )
    {
        if (preparerUserIdFromCaller == Guid.Empty)
            return Result.Failure(new Error("Signature.Request.PreparerUser", "PreparerUserId is required."));

        if (Preparer is null)
            return Result.Failure(
                new Error("Signature.Request.NoPreparer", "This request does not have a preparer assigned.")
            );

        if (Status is not (SignatureRequestStatus.InProgress or SignatureRequestStatus.Completed))
            return Result.Failure(
                new Error("Signature.Request.PreparerStatus", "Preparer can sign only after the request is InProgress.")
            );

        // A1 — firma el preparer, no cualquiera que tenga el permiso. El PTIN/EFIN identifica a un
        // profesional concreto ante el IRS: si un empleado firma con el de un colega, el PDF sellado sale
        // con una credencial ajena. Las solicitudes anteriores a esta fase no tienen UserId y conservan el
        // comportamiento de antes (§R.7: ningún chequeo nuevo rompe lo que hoy funciona); el override de
        // signature.request.manage vive una capa más arriba, en el controller.
        if (Preparer.UserId is { } preparerUserId && preparerUserId != preparerUserIdFromCaller)
            return Result.Failure(
                new Error(
                    "Signature.Request.PreparerNotSelf",
                    "Only the preparer assigned to this request can sign as preparer."
                )
            );

        if (IsPreparerSigned && PreparerSignedByUserId == preparerUserIdFromCaller)
            return Result.Success();

        if (IsPreparerSigned)
            return Result.Failure(
                new Error("Signature.Request.PreparerAlreadySigned", "Preparer signature already recorded.")
            );

        PreparerSignedByUserId = preparerUserIdFromCaller;
        PreparerSignedAtUtc = signedAtUtc;
        _ = clientIp; // no lo almacenamos aquí: es contexto staff autenticado
        _ = userAgent;
        Touch();
        return Result.Success();
    }

    // ------------------------------------------------------------------
    // Practitioner PIN — set/clear por staff, verify por firmante público
    // ------------------------------------------------------------------

    /// <summary>
    /// Asigna el hash del Practitioner PIN. Sólo permitido en <c>Draft</c> o <c>Ready</c>
    /// (no reasignable una vez enviada la solicitud — evita cambios en curso que rompan
    /// tokens vigentes). Reasignar en Draft/Ready reinicia los intentos y desbloqueos
    /// previos de todos los firmantes.
    /// </summary>
    public Result SetPractitionerPin(string pinHash, Guid setByUserId, DateTime setAtUtc)
    {
        if (string.IsNullOrWhiteSpace(pinHash))
            return Result.Failure(new Error("Signature.Request.PinHash", "PIN hash is required."));
        if (setByUserId == Guid.Empty)
            return Result.Failure(new Error("Signature.Request.PinSetter", "SetByUserId is required."));

        var editable = EnsureCanBeEdited();
        if (editable.IsFailure)
            return editable;

        PractitionerPinHash = pinHash;
        PractitionerPinSetByUserId = setByUserId;
        PractitionerPinSetAtUtc = setAtUtc;
        Touch();
        return Result.Success();
    }

    /// <summary>Quita el requerimiento de PIN. Sólo permitido en <c>Draft</c> o <c>Ready</c>.</summary>
    public Result ClearPractitionerPin()
    {
        var editable = EnsureCanBeEdited();
        if (editable.IsFailure)
            return editable;

        PractitionerPinHash = null;
        PractitionerPinSetByUserId = null;
        PractitionerPinSetAtUtc = null;
        Touch();
        return Result.Success();
    }

    /// <summary>
    /// Verifica el PIN de un firmante. El <paramref name="isMatch"/> lo produce la capa
    /// Infrastructure comparando en tiempo constante el hash almacenado contra el PIN
    /// enviado por el firmante — el dominio no ve el valor en claro ni el hash directamente.
    ///
    /// <para>Reglas:</para>
    /// <list type="bullet">
    ///   <item>Sólo se acepta en <c>InProgress</c>.</item>
    ///   <item>Falla si no hay PIN configurado.</item>
    ///   <item>Falla si el firmante está bloqueado por intentos previos.</item>
    ///   <item>Es idempotente cuando ya está verificado.</item>
    ///   <item>Si <paramref name="isMatch"/> es <c>false</c> incrementa el contador de fallos
    ///     y — al alcanzar los intentos de <see cref="VerificationPolicy"/> — bloquea al firmante.</item>
    /// </list>
    /// </summary>
    public Result VerifySignerWithPin(
        Guid signerId,
        bool isMatch,
        DateTime attemptedAtUtc,
        string? clientIp,
        string? userAgent,
        VerificationPolicy policy
    )
    {
        if (Status != SignatureRequestStatus.InProgress)
            return Result.Failure(
                new Error("Signature.Request.NotInProgress", "Only an InProgress request can accept PIN verification.")
            );

        if (!RequiresPractitionerPin)
            return Result.Failure(
                new Error("Signature.Request.PinNotConfigured", "This request does not require a practitioner PIN.")
            );

        var signer = FindSignerOrNull(signerId);
        if (signer is null)
            return Result.Failure(new Error("Signature.Request.SignerMissing", "Signer not found in this request."));
        if (IsOutOfTurn(signer))
            return NotYourTurn();

        if (signer.IsPinLockedAt(attemptedAtUtc))
            return Result.Failure(
                new Error(
                    "Signature.Signer.PinLocked",
                    "The signer is temporarily locked after too many failed attempts."
                )
            );

        if (signer.IsPinVerified)
        {
            Touch();
            return Result.Success();
        }

        if (isMatch)
        {
            var recordResult = signer.RecordPinVerified(attemptedAtUtc, clientIp, userAgent);
            if (recordResult.IsFailure)
                return recordResult;
            Touch();
            return Result.Success();
        }

        signer.RecordPinFailedAttempt(attemptedAtUtc, clientIp, userAgent, policy);
        Touch();
        return Result.Failure(new Error("Signature.Signer.PinMismatch", "The PIN provided is incorrect."));
    }

    // ------------------------------------------------------------------
    // Verification framework genérico (SMS/Email/WhatsApp/KBA)
    // Los canales concretos se conectan como consumers externos del evento
    // SignerVerificationChallengeIssuedIntegrationEvent — Signature no conoce
    // los proveedores concretos (Twilio, MessageBird, etc.).
    // ------------------------------------------------------------------

    /// <summary>
    /// Emite un challenge de verificación para el firmante en el método indicado. El
    /// <paramref name="answerHash"/> lo produce Application con el mismo hasher que el PIN
    /// (PBKDF2). La Application también publica el evento externo con el valor en claro.
    /// </summary>
    public Result<SignerVerificationChallenge> IssueVerificationChallenge(
        Guid signerId,
        SignerVerificationMethod method,
        string answerHash,
        DateTime issuedAtUtc,
        VerificationPolicy policy
    )
    {
        if (Status != SignatureRequestStatus.InProgress)
            return Result.Failure<SignerVerificationChallenge>(
                new Error(
                    "Signature.Request.NotInProgress",
                    "Only an InProgress request can issue verification challenges."
                )
            );
        if (method == SignerVerificationMethod.PractitionerPin)
            return Result.Failure<SignerVerificationChallenge>(
                new Error(
                    "Signature.Request.PinNotChallenge",
                    "PractitionerPin is not a per-signer challenge; use SetPractitionerPin."
                )
            );

        var signer = FindSignerOrNull(signerId);
        if (signer is null)
            return Result.Failure<SignerVerificationChallenge>(
                new Error("Signature.Request.SignerMissing", "Signer not found in this request.")
            );
        // El código cuesta (SMS): nunca se manda a quien todavía no tiene el turno.
        if (IsOutOfTurn(signer))
            return Result.Failure<SignerVerificationChallenge>(NotYourTurn().Error);

        // Cooldown (evita spam del endpoint público): rechaza si el firmante pidió otro challenge del MISMO
        // método hace menos de lo que fija la plataforma. Cambiar de método NO tiene cooldown.
        var recent = signer.CurrentChallengeFor(method, issuedAtUtc);
        if (recent is not null && (issuedAtUtc - recent.IssuedAtUtc) < policy.ResendCooldown)
            return Result.Failure<SignerVerificationChallenge>(
                new Error("Signature.Signer.ChallengeCooldown", "Please wait before requesting another code.")
            );

        if (RequiresPhoneNumberFor(method) && signer.PhoneNumber is null)
            return Result.Failure<SignerVerificationChallenge>(
                new Error(
                    "Signature.Signer.PhoneMissing",
                    "This verification method requires the signer to have a phone number."
                )
            );

        var expiresAt = issuedAtUtc.Add(policy.OtpLifetime);
        var challengeResult = SignerVerificationChallenge.Create(signer.Id, method, answerHash, issuedAtUtc, expiresAt);
        if (challengeResult.IsFailure)
            return challengeResult;

        var attachResult = signer.AttachChallenge(challengeResult.Value, issuedAtUtc);
        if (attachResult.IsFailure)
            return Result.Failure<SignerVerificationChallenge>(attachResult.Error);

        Touch();
        return challengeResult;
    }

    /// <summary>
    /// Verifica la respuesta que envió el firmante contra el challenge activo del método
    /// indicado. <paramref name="isMatch"/> lo produce Application comparando en tiempo
    /// constante. La regla de lockout se apoya en el contador genérico del Signer.
    /// </summary>
    public Result VerifyVerificationChallenge(
        Guid signerId,
        SignerVerificationMethod method,
        bool isMatch,
        DateTime attemptedAtUtc,
        string? clientIp,
        string? userAgent,
        VerificationPolicy policy
    )
    {
        if (Status != SignatureRequestStatus.InProgress)
            return Result.Failure(
                new Error("Signature.Request.NotInProgress", "Only an InProgress request can accept verification.")
            );
        if (method == SignerVerificationMethod.PractitionerPin)
            return Result.Failure(
                new Error("Signature.Request.PinNotChallenge", "Use VerifySignerWithPin for PractitionerPin.")
            );

        var signer = FindSignerOrNull(signerId);
        if (signer is null)
            return Result.Failure(new Error("Signature.Request.SignerMissing", "Signer not found in this request."));

        if (signer.IsPinLockedAt(attemptedAtUtc))
            return Result.Failure(
                new Error(
                    "Signature.Signer.PinLocked",
                    "The signer is temporarily locked after too many failed attempts."
                )
            );

        var current = signer.CurrentChallengeFor(method, attemptedAtUtc);
        if (current is null)
            return Result.Failure(
                new Error("Signature.Signer.NoActiveChallenge", "No active challenge for this method.")
            );

        if (isMatch)
        {
            var consume = signer.ConsumeChallenge(current, attemptedAtUtc);
            if (consume.IsFailure)
                return consume;
            // SP-04: el código no da por bueno el PIN; cada uno se verifica por su lado.
            signer.RecordChallengePassed(clientIp, userAgent);
            Touch();
            return Result.Success();
        }

        signer.RecordPinFailedAttempt(attemptedAtUtc, clientIp, userAgent, policy);
        Touch();
        return Result.Failure(new Error("Signature.Signer.ChallengeMismatch", "The verification code is incorrect."));
    }

    private static bool RequiresPhoneNumberFor(SignerVerificationMethod method) =>
        method is SignerVerificationMethod.SmsOtp or SignerVerificationMethod.WhatsAppOtp;

    /// <summary>
    /// Registra la aceptación del consent para un firmante concreto. Idempotente.
    /// Solo aplica cuando la solicitud tiene <c>RequiresConsent = true</c>; caso
    /// contrario devuelve error para no ocultar ambigüedades semánticas al caller.
    /// </summary>
    public Result AcceptSignerConsent(Guid signerId, DateTime acceptedAtUtc, string? clientIp, string? userAgent)
    {
        if (Status != SignatureRequestStatus.InProgress)
            return Result.Failure(
                new Error("Signature.Request.NotInProgress", "Only an InProgress request can capture consent.")
            );

        if (!RequiresConsent)
            return Result.Failure(
                new Error("Signature.Request.ConsentNotRequired", "This request does not require consent.")
            );

        var signer = FindSignerOrNull(signerId);
        if (signer is null)
            return Result.Failure(new Error("Signature.Request.SignerMissing", "Signer not found in this request."));
        if (IsOutOfTurn(signer))
            return NotYourTurn();

        var recordResult = signer.RecordConsentAcceptance(acceptedAtUtc, clientIp, userAgent);
        if (recordResult.IsFailure)
            return recordResult;

        Touch();
        return Result.Success();
    }

    /// <summary>
    /// Marca la primera apertura del enlace público por el firmante. Idempotente.
    /// Aplica en cualquier estado no terminal (Draft/Ready/InProgress) para no perder
    /// la trazabilidad si la vista ocurre antes de Send.
    /// </summary>
    public Result RecordSignerFirstView(Guid signerId, DateTime viewedAtUtc, string? clientIp, string? userAgent)
    {
        if (IsTerminal())
            return Result.Failure(new Error("Signature.Request.Terminal", "Cannot record view on a terminal request."));

        var signer = FindSignerOrNull(signerId);
        if (signer is null)
            return Result.Failure(new Error("Signature.Request.SignerMissing", "Signer not found in this request."));

        signer.RecordFirstView(viewedAtUtc, clientIp, userAgent);
        Touch();
        return Result.Success();
    }

    /// <summary>
    /// F5 — Marca la primera vez que el firmante vio el DOCUMENTO. Semántica distinta a
    /// <see cref="RecordSignerFirstView"/>: ésta se dispara al servir los bytes del PDF.
    /// Idempotente. Permitida en no-terminal.
    /// </summary>
    public Result RecordSignerDocumentFirstView(
        Guid signerId,
        Guid documentId,
        DateTime viewedAtUtc,
        string? clientIp,
        string? userAgent
    )
    {
        if (IsTerminal())
            return Result.Failure(
                new Error("Signature.Request.Terminal", "Cannot record document view on a terminal request.")
            );

        var signer = FindSignerOrNull(signerId);
        if (signer is null)
            return Result.Failure(new Error("Signature.Request.SignerMissing", "Signer not found in this request."));

        if (FindDocumentOrNull(documentId) is null)
            return Result.Failure(
                new Error("Signature.Request.DocumentMissing", "Document not found in this request.")
            );

        var recorded = signer.RecordDocumentFirstView(documentId, viewedAtUtc, clientIp, userAgent);
        if (recorded.IsFailure)
            return recorded;

        Touch();
        return Result.Success();
    }

    /// <summary>
    /// Ancla los valores que el firmante escribió en sus campos de texto (P4), justo antes de
    /// firmar. Delega en el firmante la validación (propiedad del campo, tipo <c>Text</c>,
    /// requeridos completos). Idempotente: reemplaza cualquier captura previa del mismo firmante.
    /// </summary>
    public Result CaptureSignerFieldValues(
        Guid signerId,
        IReadOnlyList<Guid> documentIds,
        IReadOnlyList<SignerFieldValueInput> values,
        DateTime capturedAtUtc
    )
    {
        if (Status != SignatureRequestStatus.InProgress)
            return Result.Failure(
                new Error("Signature.Request.NotInProgress", "Only an InProgress request can capture field values.")
            );

        var signer = FindSignerOrNull(signerId);
        if (signer is null)
            return Result.Failure(new Error("Signature.Request.SignerMissing", "Signer not found in this request."));

        var result = signer.CaptureFieldValues(documentIds, values, capturedAtUtc);
        if (result.IsFailure)
            return result;

        Touch();
        return Result.Success();
    }

    [Obsolete("Pass the selected DocumentIds explicitly for multi-document requests.")]
    public Result CaptureSignerFieldValues(
        Guid signerId,
        IReadOnlyList<SignerFieldValueInput> values,
        DateTime capturedAtUtc
    )
    {
        var signer = FindSignerOrNull(signerId);
        if (signer is null)
            return Result.Failure(new Error("Signature.Request.SignerMissing", "Signer not found in this request."));

        return CaptureSignerFieldValues(
            signerId,
            signer.Fields.Select(field => field.DocumentId).Distinct().ToList(),
            values,
            capturedAtUtc
        );
    }

    public bool IsDocumentReadyForSealing(Guid documentId)
    {
        if (Status is not (SignatureRequestStatus.InProgress or SignatureRequestStatus.Completed))
            return false;

        if (FindDocumentOrNull(documentId) is null)
            return false;

        var participants = _signers
            .Where(signer => signer.Fields.Any(field => field.DocumentId == documentId))
            .ToList();
        return participants.Count > 0
            && participants.All(signer =>
                signer.DocumentCompletions.Any(completion => completion.DocumentId == documentId)
            );
    }

    /// <summary>
    /// Registra la firma de un signer específico y transiciona a <c>Completed</c> si es
    /// el último pendiente. Idempotente.
    /// </summary>
    public Result MarkSignerSigned(Guid signerId, DateTime signedAtUtc, string? clientIp, string? userAgent) =>
        MarkSignerSigned(
            signerId,
            signedAtUtc,
            SignatureCaptureMethod.Typed,
            typedName: null,
            signatureImageFileId: null,
            clientIp,
            userAgent
        );

    /// <summary>
    /// Marca al firmante como Signed capturando el método (Typed/Drawn/Uploaded) y la
    /// evidencia asociada (typed name o FileId de imagen). Transiciona a Completed si es
    /// el último firmante. Idempotente si el firmante ya está Signed.
    /// </summary>
    public Result MarkSignerSigned(
        Guid signerId,
        DateTime signedAtUtc,
        SignatureCaptureMethod captureMethod,
        string? typedName,
        Guid? signatureImageFileId,
        string? clientIp,
        string? userAgent
    )
    {
        var signer = FindSignerOrNull(signerId);
        if (signer is null)
            return Result.Failure(new Error("Signature.Request.SignerMissing", "Signer not found in this request."));

        var completed = MarkSignerDocumentsCompleted(
            signerId,
            signer.Fields.Select(field => field.DocumentId).Distinct().ToList(),
            signedAtUtc,
            captureMethod,
            typedName,
            signatureImageFileId,
            clientIp,
            userAgent
        );
        return completed.IsSuccess ? Result.Success() : Result.Failure(completed.Error);
    }

    /// <summary>Valida la evidencia sin mutar: va antes de anclar los valores de los campos.</summary>
    public Result ValidateSignatureEvidence(
        Guid signerId,
        SignatureCaptureMethod captureMethod,
        string? typedName,
        Guid? signatureImageFileId
    )
    {
        var signer = FindSignerOrNull(signerId);
        if (signer is null)
            return Result.Failure(new Error("Signature.Request.SignerMissing", "Signer not found in this request."));

        return captureMethod switch
        {
            SignatureCaptureMethod.Typed => ValidateTypedName(signer, typedName),
            SignatureCaptureMethod.Drawn or SignatureCaptureMethod.Uploaded => ValidateImageFileId(
                signatureImageFileId
            ),
            _ => Result.Failure(new Error("Signature.Public.UnknownMethod", "Unknown signature capture method.")),
        };
    }

    private static Result ValidateTypedName(Signer signer, string? typedName)
    {
        if (string.IsNullOrWhiteSpace(typedName))
            return Result.Failure(
                new Error("Signature.Public.TypedNameEmpty", "Typed name is required for Typed method.")
            );

        return signer.FullName.Matches(typedName) ? Result.Success() : Result.Failure(TypedNameMismatch);
    }

    private static Result ValidateImageFileId(Guid? fileId)
    {
        if (fileId is null || fileId == Guid.Empty)
            return Result.Failure(
                new Error(
                    "Signature.Public.ImageRequired",
                    "SignatureImageFileId is required for Drawn/Uploaded methods."
                )
            );
        return Result.Success();
    }

    /// <summary>Completes only selected documents and keeps the signer active until all are complete.</summary>
    public Result<IReadOnlyList<Guid>> MarkSignerDocumentsCompleted(
        Guid signerId,
        IReadOnlyList<Guid> documentIds,
        DateTime signedAtUtc,
        SignatureCaptureMethod captureMethod,
        string? typedName,
        Guid? signatureImageFileId,
        string? clientIp,
        string? userAgent
    )
    {
        if (Status != SignatureRequestStatus.InProgress)
            return Result.Failure<IReadOnlyList<Guid>>(
                new Error("Signature.Request.NotInProgress", "Only an InProgress request can accept signatures.")
            );

        var signer = FindSignerOrNull(signerId);
        if (signer is null)
            return Result.Failure<IReadOnlyList<Guid>>(
                new Error("Signature.Request.SignerMissing", "Signer not found in this request.")
            );

        if (RequiresConsent && !signer.HasAcceptedConsent)
            return Result.Failure<IReadOnlyList<Guid>>(
                new Error("Signature.Request.ConsentRequired", "Signer must accept the consent before signing.")
            );

        if (RequiresPractitionerPin && !signer.IsPinVerified)
            return Result.Failure<IReadOnlyList<Guid>>(
                new Error(
                    "Signature.Request.PinVerificationRequired",
                    "Signer must verify the practitioner PIN before signing."
                )
            );

        // OTP por firmante: espejo del gate del PIN, pero a nivel de cada firmante. Si tiene
        // un método requerido y no completó su challenge, no puede firmar.
        if (signer.RequiredVerificationMethod is { } requiredMethod && !signer.HasCompletedVerification(requiredMethod))
            return Result.Failure<IReadOnlyList<Guid>>(
                new Error(
                    "Signature.Request.VerificationRequired",
                    "Signer must complete identity verification before signing."
                )
            );

        if (RequiresSequentialSigning && !IsSignerNextInSequence(signer))
            return Result.Failure<IReadOnlyList<Guid>>(
                new Error(
                    "Signature.Request.NotYourTurn",
                    "This request is sequential and it is not this signer's turn yet."
                )
            );

        // Sin nombre (firma sin evidencia tipeada) no hay nada que comparar; lo exige ValidateSignatureEvidence.
        if (
            captureMethod == SignatureCaptureMethod.Typed
            && typedName is not null
            && !signer.FullName.Matches(typedName)
        )
            return Result.Failure<IReadOnlyList<Guid>>(TypedNameMismatch);

        var participatingDocumentIds = signer.Fields.Select(field => field.DocumentId).Distinct().ToList();
        var recordResult = signer.CompleteDocuments(
            documentIds,
            participatingDocumentIds,
            signedAtUtc,
            captureMethod,
            typedName,
            signatureImageFileId,
            clientIp,
            userAgent
        );
        if (recordResult.IsFailure)
            return Result.Failure<IReadOnlyList<Guid>>(recordResult.Error);

        // F7 — engancha la copia parcial una vez. El consumer la lee después via query y la emite.
        if (SendPartialCopyOnEachSignature && PartialCopyAudience.Includes(signer.Id))
            signer.MarkDocumentPartialCopiesRequested(recordResult.Value, signedAtUtc);

        if (AllSignersHaveSigned())
            TransitionToCompleted(signedAtUtc);
        else
            Touch();

        return Result.Success<IReadOnlyList<Guid>>(recordResult.Value);
    }

    public Result MarkSignerRejected(
        Guid signerId,
        DateTime rejectedAtUtc,
        string? reason,
        string? clientIp,
        string? userAgent
    )
    {
        if (Status != SignatureRequestStatus.InProgress)
            return Result.Failure(
                new Error("Signature.Request.NotInProgress", "Only an InProgress request can be rejected by a signer.")
            );

        var signer = FindSignerOrNull(signerId);
        if (signer is null)
            return Result.Failure(new Error("Signature.Request.SignerMissing", "Signer not found in this request."));
        if (IsOutOfTurn(signer))
            return NotYourTurn();

        var recordResult = signer.RecordRejected(rejectedAtUtc, reason, clientIp, userAgent);
        if (recordResult.IsFailure)
            return recordResult;

        Status = SignatureRequestStatus.Rejected;
        RejectedAtUtc = rejectedAtUtc;
        RejectedBySignerId = signerId;
        BumpRevocationEpoch();
        Touch();
        return Result.Success();
    }

    public Result Cancel(DateTime canceledAtUtc)
    {
        if (IsTerminal())
            return Result.Failure(new Error("Signature.Request.Terminal", "Cannot cancel a terminal request."));

        Status = SignatureRequestStatus.Canceled;
        CanceledAtUtc = canceledAtUtc;
        BumpRevocationEpoch();
        Touch();
        return Result.Success();
    }

    /// <summary>
    /// Borrado permanente: sólo un borrador sin enviar (Draft o Ready). Una vez enviada la
    /// solicitud se cancela, no se borra — hay firmantes, enlaces y auditoría de por medio.
    /// </summary>
    public Result EnsureCanBeDeleted()
    {
        if (Status is SignatureRequestStatus.Draft or SignatureRequestStatus.Ready)
            return Result.Success();

        return Result.Failure(
            new Error(
                "Signature.Request.NotDeletable",
                "Only an unsent draft can be deleted. Sent, completed, canceled or expired requests are kept for your records."
            )
        );
    }

    // ------------------------------------------------------------------
    // Legal hold (Fase 9) — bloquea purga por retention hasta que se levante
    // ------------------------------------------------------------------

    public const int MaxLegalHoldReasonLength = 500;

    /// <summary>Coloca un legal hold. Idempotente: reasignar por el mismo usuario refresca timestamp.</summary>
    public Result PlaceLegalHold(Guid placedByUserId, string reason)
    {
        if (placedByUserId == Guid.Empty)
            return Result.Failure(new Error("Signature.Request.LegalHoldUser", "PlacedByUserId is required."));
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure(new Error("Signature.Request.LegalHoldReason", "Legal hold reason is required."));
        var trimmed = reason.Trim();
        if (trimmed.Length > MaxLegalHoldReasonLength)
            return Result.Failure(
                new Error(
                    "Signature.Request.LegalHoldReasonLength",
                    $"Reason cannot exceed {MaxLegalHoldReasonLength} chars."
                )
            );

        LegalHold = true;
        LegalHoldReason = trimmed;
        LegalHoldPlacedByUserId = placedByUserId;
        LegalHoldPlacedAtUtc = DateTime.UtcNow;
        LegalHoldLiftedByUserId = null;
        LegalHoldLiftedAtUtc = null;
        Touch();
        return Result.Success();
    }

    /// <summary>Levanta el legal hold. Idempotente si ya estaba levantado.</summary>
    public Result LiftLegalHold(Guid liftedByUserId)
    {
        if (liftedByUserId == Guid.Empty)
            return Result.Failure(new Error("Signature.Request.LegalHoldUser", "LiftedByUserId is required."));
        if (!LegalHold)
            return Result.Success();

        LegalHold = false;
        LegalHoldLiftedByUserId = liftedByUserId;
        LegalHoldLiftedAtUtc = DateTime.UtcNow;
        Touch();
        return Result.Success();
    }

    // ------------------------------------------------------------------
    // PB-07 — "Delete client": quita los datos personales del cliente en esta solicitud
    // ------------------------------------------------------------------

    /// <summary>
    /// Anonimiza los firmantes mapeados al cliente y suelta sus copias. La auditoría encadenada no se toca. Con legal
    /// hold no se cambia nada. Devuelve cuántos firmantes cambiaron (0 en un reintento).
    /// </summary>
    public Result<int> EraseCustomerData(Guid customerId)
    {
        if (customerId == Guid.Empty)
            return Result.Failure<int>(new Error("Signature.Request.ErasureCustomer", "CustomerId is required."));
        if (LegalHold)
            return Result.Failure<int>(
                new Error("Signature.Request.LegalHold", "The request is under legal hold and cannot be erased.")
            );

        var changed = _signers.Where(signer => signer.MappedCustomerId == customerId).Count(s => s.EraseCustomerData());
        var copies = _customerCopies.RemoveAll(copy => copy.CustomerId == customerId);
        if (changed > 0 || copies > 0)
            Touch();
        return Result.Success(changed);
    }

    /// <summary>Registra que se emitió una tanda de reminders. No transiciona estado — solo actualiza contadores.</summary>
    public Result RecordReminderDispatched(DateTime sentAtUtc)
    {
        if (IsTerminal())
            return Result.Failure(
                new Error("Signature.Request.Terminal", "Cannot dispatch reminders on a terminal request.")
            );
        if (Status != SignatureRequestStatus.InProgress)
            return Result.Failure(
                new Error("Signature.Request.NotInProgress", "Only InProgress requests receive reminders.")
            );

        LastReminderSentAtUtc = sentAtUtc;
        RemindersSent++;
        Touch();
        return Result.Success();
    }

    /// <summary>F7 — el consumer registra que la copia parcial de un signer fue subida a CloudStorage.</summary>
    public Result RecordPartialCopySent(Guid signerId, Guid fileId, DateTime sentAtUtc)
    {
        var signer = FindSignerOrNull(signerId);
        if (signer is null)
            return Result.Failure(new Error("Signature.Request.SignerMissing", "Signer not found in this request."));

        signer.MarkPartialCopySent(fileId, sentAtUtc);
        Touch();
        return Result.Success();
    }

    public Result RecordDocumentPartialCopySent(Guid signerId, Guid documentId, Guid fileId, DateTime sentAtUtc)
    {
        var signer = FindSignerOrNull(signerId);
        if (signer is null)
            return Result.Failure(new Error("Signature.Request.SignerMissing", "Signer not found in this request."));

        signer.MarkDocumentPartialCopySent(documentId, fileId, sentAtUtc);
        Touch();
        return Result.Success();
    }

    /// <summary>F7 — el consumer registra el motivo de fallo al entregar la copia parcial.</summary>
    public Result RecordPartialCopyFailed(Guid signerId, string reason)
    {
        var signer = FindSignerOrNull(signerId);
        if (signer is null)
            return Result.Failure(new Error("Signature.Request.SignerMissing", "Signer not found in this request."));

        signer.MarkPartialCopyFailed(reason);
        Touch();
        return Result.Success();
    }

    public Result RecordDocumentPartialCopyFailed(Guid signerId, Guid documentId, string reason)
    {
        var signer = FindSignerOrNull(signerId);
        if (signer is null)
            return Result.Failure(new Error("Signature.Request.SignerMissing", "Signer not found in this request."));

        signer.MarkDocumentPartialCopyFailed(documentId, reason);
        Touch();
        return Result.Success();
    }

    public Result MarkExpired(DateTime expiredAtUtc)
    {
        if (IsTerminal())
            return Result.Failure(new Error("Signature.Request.Terminal", "Cannot expire a terminal request."));

        // F7 — una request sin expiración no debería expirar nunca. Si llega aquí, es un bug del caller.
        if (!ExpirationEnabled)
            return Result.Failure(
                new Error("Signature.Request.ExpirationDisabled", "This request has no expiration; cannot expire.")
            );

        Status = SignatureRequestStatus.Expired;
        ExpiredAtUtc = expiredAtUtc;
        foreach (var signer in _signers)
            signer.RecordExpired();

        BumpRevocationEpoch();
        Touch();
        return Result.Success();
    }

    /// <summary>
    /// Reposición: todos los firmantes firmaron pero la solicitud quedó sin completar (dos firmas que se
    /// pisaron). Devuelve <c>true</c> si la completó ahora y <c>false</c> si ya estaba completada.
    /// Una <c>Expired</c> solo se completa con <paramref name="allowExpired"/> (D-SIG-1).
    /// </summary>
    public Result<bool> ReconcileCompletion(DateTime nowUtc, bool allowExpired)
    {
        var evaluation = EvaluateCompletionReconciliation(allowExpired);
        if (evaluation.IsFailure || !evaluation.Value)
            return evaluation;

        TransitionToCompleted(nowUtc);
        return Result.Success(true);
    }

    /// <summary>Lo mismo que <see cref="ReconcileCompletion"/> sin modificar nada (simulación).</summary>
    public Result<bool> EvaluateCompletionReconciliation(bool allowExpired)
    {
        if (Status == SignatureRequestStatus.Completed)
            return Result.Success(false);

        var reconcilable =
            Status == SignatureRequestStatus.InProgress || (allowExpired && Status == SignatureRequestStatus.Expired);
        if (!reconcilable)
            return Result.Failure<bool>(
                new Error(
                    "Signature.Request.NotReconcilable",
                    $"A request in status {Status} cannot be completed by reconciliation."
                )
            );

        if (!AllSignersHaveSigned())
            return Result.Failure<bool>(
                new Error("Signature.Request.SignersPending", "Not every signer has signed this request.")
            );

        return Result.Success(true);
    }

    public void MarkSealingFailed(DateTime failedAtUtc)
    {
        SealingFailedAtUtc = failedAtUtc;
        Touch();
    }

    /// <summary>Reseal manual: el job vuelve a considerar la solicitud.</summary>
    public void ClearSealingFailure()
    {
        if (SealingFailedAtUtc is null)
            return;

        SealingFailedAtUtc = null;
        Touch();
    }

    /// <summary>
    /// SP-19 (D-98): un enlace abierto que se creó sin vencimiento recibe uno. Solo toca las columnas del
    /// vencimiento (ni la fecha de edición ni la época de revocación). False si ya vencía o no está abierto.
    /// </summary>
    public bool AssignMissingExpiration(DateTime expiresAtUtc)
    {
        if (Status != SignatureRequestStatus.InProgress || (ExpirationEnabled && ExpiresAtUtc is not null))
            return false;
        ExpirationEnabled = true;
        TokenExpirationHours ??= DefaultLinkLifetimeHours;
        ExpiresAtUtc = DateTime.SpecifyKind(expiresAtUtc, DateTimeKind.Utc);
        return true;
    }

    /// <summary>
    /// SP-19 (D-98): un enlace viejo sin vencimiento propio vence con su solicitud; si la solicitud ya se cerró
    /// sin reloj, 30 días después del cierre.
    /// </summary>
    public bool HasLinkWithoutExpirationEnded(DateTime nowUtc)
    {
        var endsAt = ExpiresAtUtc;
        if (endsAt is null && IsTerminal())
            endsAt = (CompletedAtUtc ?? CanceledAtUtc ?? UpdatedAtUtc).AddHours(DefaultLinkLifetimeHours);
        return endsAt <= nowUtc;
    }

    /// <summary>SP-19 (D-98): reenviar da al enlace su vida completa desde ahora; nunca lo acorta.</summary>
    public Result RenewExpirationForResend(DateTime nowUtc)
    {
        if (Status != SignatureRequestStatus.InProgress)
            return Result.Failure(
                new Error("Signature.Request.NotInProgress", "Only InProgress requests can resend invitations.")
            );
        ExpirationEnabled = true;
        TokenExpirationHours ??= DefaultLinkLifetimeHours;
        var renewed = nowUtc.AddHours(TokenExpirationHours.Value);
        if (ExpiresAtUtc is not DateTime current || renewed > current)
        {
            ExpiresAtUtc = renewed;
            Touch();
        }
        return Result.Success();
    }

    public Result ExtendExpiration(SignatureLimits limits, int additionalHours)
    {
        if (IsTerminal())
            return Result.Failure(new Error("Signature.Request.Terminal", "Cannot extend a terminal request."));

        // F7 — sin expiración no hay reloj que mover.
        if (!ExpirationEnabled || ExpiresAtUtc is not DateTime currentExpiresAt)
            return Result.Failure(
                new Error("Signature.Request.ExpirationDisabled", "This request has no expiration; nothing to extend.")
            );

        if (additionalHours < SignatureLimits.MinTokenHours || additionalHours > limits.MaxTokenHours)
            return Result.Failure(
                new Error(
                    "Signature.Request.ExtendRange",
                    $"Additional hours must be between {SignatureLimits.MinTokenHours} and {limits.MaxTokenHours}."
                )
            );

        ExpiresAtUtc = currentExpiresAt.AddHours(additionalHours);
        BumpRevocationEpoch();
        Touch();
        return Result.Success();
    }

    // ------------------------------------------------------------------
    // Sealing (Fase 4) — reservado para completar cuando exista el worker
    // ------------------------------------------------------------------

    /// <summary>
    /// Registra en una sola transición el resultado del sealing (archivo sellado, hash
    /// post y — opcionalmente — el Certificate of Completion). Idempotente: si el
    /// mismo <paramref name="sealedFileId"/> ya está registrado, devuelve éxito sin
    /// duplicar cambios.
    /// </summary>
    [Obsolete("Use MarkDocumentSealed with an explicit DocumentId, then RecordCertificate.")]
    public Result MarkSealed(Guid sealedFileId, DocumentHash sealedHash, Guid? certificateFileId)
    {
        if (_documents.Count != 1)
            return Result.Failure(
                new Error("Signature.Request.DocumentRequired", "DocumentId is required for multi-document requests.")
            );

        var sealResult = MarkDocumentSealed(_documents[0].Id, sealedFileId, sealedHash, DateTime.UtcNow);
        if (sealResult.IsFailure || certificateFileId is null)
            return sealResult;
        return RecordCertificate(certificateFileId.Value);
    }

    [Obsolete("Use MarkDocumentSealed with an explicit DocumentId.")]
    public Result RecordSealedDocument(Guid sealedFileId, DocumentHash sealedHash)
    {
        return _documents.Count == 1
            ? MarkDocumentSealed(_documents[0].Id, sealedFileId, sealedHash, DateTime.UtcNow)
            : Result.Failure(
                new Error("Signature.Request.DocumentRequired", "DocumentId is required for multi-document requests.")
            );
    }

    /// <summary>
    /// Archivos finales que aún no están en el portal de los clientes firmantes. Con varios clientes, cada
    /// uno recibe los documentos que firmó y sus certificados; el certificado único de la solicitud va a
    /// todos. Con un solo cliente no hay copias: el original ya queda en su carpeta.
    /// </summary>
    public IReadOnlyList<PendingCustomerCopy> PendingCustomerCopies()
    {
        var customers = _signers
            .Where(signer => signer.MappedCustomerId is not null)
            .Select(signer => signer.MappedCustomerId!.Value)
            .Distinct()
            .ToList();
        if (customers.Count < 2)
            return [];

        var wanted = new List<PendingCustomerCopy>();
        foreach (var document in _documents)
        {
            var signersOfDocument = _signers
                .Where(signer =>
                    signer.MappedCustomerId is not null && signer.Fields.Any(field => field.DocumentId == document.Id)
                )
                .Select(signer => signer.MappedCustomerId!.Value)
                .Distinct()
                .ToList();
            foreach (var customerId in signersOfDocument)
            {
                if (document.SealedFileId is { } sealedFileId)
                    wanted.Add(new PendingCustomerCopy(sealedFileId, customerId));
                if (document.CertificateFileId is { } documentCertificate)
                    wanted.Add(new PendingCustomerCopy(documentCertificate, customerId));
            }
        }
        if (CertificateFileId is { } requestCertificate)
            wanted.AddRange(customers.Select(customerId => new PendingCustomerCopy(requestCertificate, customerId)));

        return wanted
            .Distinct()
            .Where(pending =>
                !_customerCopies.Any(copy =>
                    copy.SourceFileId == pending.SourceFileId && copy.CustomerId == pending.CustomerId
                )
            )
            .ToList();
    }

    /// <summary>Idempotente: una sola copia por (archivo, cliente).</summary>
    public Result RecordCustomerCopy(Guid sourceFileId, Guid customerId, Guid copyFileId, DateTime nowUtc)
    {
        if (sourceFileId == Guid.Empty || customerId == Guid.Empty || copyFileId == Guid.Empty)
            return Result.Failure(
                new Error("Signature.Request.CustomerCopy", "Source, customer and copy are required.")
            );
        if (_customerCopies.Any(copy => copy.SourceFileId == sourceFileId && copy.CustomerId == customerId))
            return Result.Success();

        _customerCopies.Add(CustomerFileCopy.Create(Id, sourceFileId, customerId, copyFileId, nowUtc));
        Touch();
        return Result.Success();
    }

    public Result RecordCertificate(Guid certificateFileId)
    {
        if (Status != SignatureRequestStatus.Completed)
            return Result.Failure(
                new Error("Signature.Request.NotCompleted", "Certificate can only be attached to a completed request.")
            );

        if (certificateFileId == Guid.Empty)
            return Result.Failure(new Error("Signature.Request.CertificateFile", "CertificateFileId is required."));

        if (!AllDocumentsSealed())
            return Result.Failure(
                new Error(
                    "Signature.Request.DocumentsNotSealed",
                    "The certificate can only be attached after every document has been sealed."
                )
            );

        CertificateFileId = certificateFileId;
        Touch();
        return Result.Success();
    }

    public Result RecordDocumentCertificate(Guid documentId, Guid certificateFileId)
    {
        if (Status != SignatureRequestStatus.Completed)
            return Result.Failure(
                new Error("Signature.Request.NotCompleted", "Certificate can only be attached to a completed request.")
            );

        if (CertificateGenerationMode != CertificateGenerationMode.PerDocument)
            return Result.Failure(
                new Error(
                    "Signature.Request.CertificateModeMismatch",
                    "Document certificates require PerDocument certificate generation mode."
                )
            );

        var document = _documents.Find(candidate => candidate.Id == documentId);
        if (document is null)
            return Result.Failure(new Error("Signature.Request.DocumentNotFound", "Document was not found."));

        var result = document.RecordCertificate(certificateFileId);
        if (result.IsSuccess)
            Touch();
        return result;
    }

    public bool AllCertificateArtifactsGenerated() =>
        !GenerateCertificate
        || (
            CertificateGenerationMode == CertificateGenerationMode.SingleForRequest
                ? CertificateFileId is not null
                : _documents.Count > 0 && _documents.All(document => document.CertificateFileId is not null)
        );

    /// <summary>
    /// CloudStorage rechazó guardar un archivo final (<paramref name="fileId"/>): nunca existirá. Suelta la
    /// referencia solo si sigue apuntando a ese archivo, para que la solicitud no ofrezca una descarga
    /// inexistente y el pipeline de sellado (re-entrante) pueda regenerarlo. Un sellado rechazado vuelve
    /// el documento a "por sellar" y suelta también el certificado de la solicitud, que atestigua el hash
    /// de todos los documentos. Devuelve qué se soltó y los certificados (archivos existentes) que quedaron
    /// desligados, o <c>null</c> si nada lo referencia (idempotente).
    /// </summary>
    public SealingArtifactRelease? ReleaseRejectedArtifact(Guid fileId)
    {
        if (fileId == Guid.Empty)
            return null;

        var sealedDocument = _documents.Find(document => document.SealedFileId == fileId);
        if (sealedDocument is not null)
        {
            Guid?[] detached = [sealedDocument.CertificateFileId, CertificateFileId];
            sealedDocument.ReleaseSeal();
            CertificateFileId = null;
            Touch();
            return new SealingArtifactRelease(
                SealingArtifactKind.SealedDocument,
                detached.Where(id => id is not null).Select(id => id!.Value).Distinct().ToList()
            );
        }

        if (CertificateFileId == fileId)
        {
            CertificateFileId = null;
            Touch();
            return new SealingArtifactRelease(SealingArtifactKind.RequestCertificate, []);
        }

        var certifiedDocument = _documents.Find(document => document.CertificateFileId == fileId);
        if (certifiedDocument is null)
            return null;

        certifiedDocument.ReleaseCertificate();
        Touch();
        return new SealingArtifactRelease(SealingArtifactKind.DocumentCertificate, []);
    }

    // ==================================================================
    // Helpers privados — cada uno con propósito único
    // ==================================================================

    private static Result ValidateFactoryInputs(
        Guid tenantId,
        Guid createdByUserId,
        string title,
        string? description,
        int tokenExpirationHours,
        SignatureLimits limits
    )
    {
        if (tenantId == Guid.Empty)
            return Result.Failure(new Error("Signature.Request.Tenant", "TenantId is required."));

        if (createdByUserId == Guid.Empty)
            return Result.Failure(new Error("Signature.Request.CreatedBy", "CreatedByUserId is required."));

        if (string.IsNullOrWhiteSpace(title))
            return Result.Failure(new Error("Signature.Request.Title", "Title is required."));

        var trimmedTitle = title.Trim();
        if (trimmedTitle.Length is < MinTitleLength or > MaxTitleLength)
            return Result.Failure(
                new Error(
                    "Signature.Request.Title",
                    $"Title must be between {MinTitleLength} and {MaxTitleLength} characters."
                )
            );

        if (description is not null && description.Length > MaxDescriptionLength)
            return Result.Failure(
                new Error(
                    "Signature.Request.Description",
                    $"Description cannot exceed {MaxDescriptionLength} characters."
                )
            );

        var hoursCheck = limits.CheckTokenHours(tokenExpirationHours);
        if (hoursCheck.IsFailure)
            return hoursCheck;

        return Result.Success();
    }

    /// <summary>
    /// Regla de edición: solo se puede modificar la solicitud en <c>Draft</c> o <c>Ready</c> (aún no
    /// enviada). Devuelve <see cref="Result.Failure"/> — NO lanza — para que la API responda 4xx en vez
    /// de 500 cuando el actor intenta editar una solicitud ya enviada/completada (p. ej. fijar el PIN).
    /// </summary>
    // La existencia de la categoría (sistema o custom del tenant) la valida el handler contra el repo;
    // aquí solo se guarda la forma (no vacía, dentro del largo).
    private static Result ValidateCategory(string category)
    {
        if (string.IsNullOrWhiteSpace(category))
            return Result.Failure(new Error("Signature.Request.Category", "Category is required."));
        if (category.Trim().Length > MaxCategoryLength)
            return Result.Failure(
                new Error("Signature.Request.Category", $"Category cannot exceed {MaxCategoryLength} characters.")
            );
        return Result.Success();
    }

    private Result EnsureCanBeEdited() =>
        Status is SignatureRequestStatus.Draft or SignatureRequestStatus.Ready ? Result.Success()
        : Status == SignatureRequestStatus.Scheduled
            ? Result.Failure(
                new Error(
                    "Signature.Request.Scheduled",
                    "This request is scheduled to send. Cancel the schedule to edit it."
                )
            )
        : Result.Failure(
            new Error(
                "Signature.Request.NotEditable",
                $"This request can no longer be edited (status {Status}); only draft or ready requests can be changed."
            )
        );

    /// <summary>
    /// Registra el jti del token recién emitido para un firmante y devuelve el jti anterior (o
    /// <c>null</c>) para revocarlo. Lo usan Send (primer token) y Resend (rota y revoca el viejo).
    /// </summary>
    public string? RotateSignerToken(Guid signerId, string tokenId)
    {
        var signer = FindSignerOrNull(signerId);
        if (signer is null)
            return null;

        var previous = signer.RotateCurrentToken(tokenId);
        Touch();
        return previous;
    }

    private bool EmailAlreadyPresent(SignerEmail email) => _signers.Any(s => s.Email.Value == email.Value);

    private int NextOrder() => _signers.Count == 0 ? 1 : _signers.Max(s => s.Order) + 1;

    private void NormalizeSignerOrder()
    {
        var ordered = _signers.OrderBy(s => s.Order).ToList();
        for (var i = 0; i < ordered.Count; i++)
            ordered[i].Reorder(i + 1);

        _signers.Clear();
        _signers.AddRange(ordered);
    }

    private Signer? FindSignerOrNull(Guid signerId) => _signers.Find(s => s.Id == signerId);

    private Result ValidateDocumentsForSend()
    {
        if (_documents.Count == 0)
            return Result.Failure(
                new Error("Signature.Request.NoDocuments", "The request must have at least one document.")
            );
        var rejected = _documents.Find(document => document.VerificationStatus == DocumentVerificationStatus.Rejected);
        if (rejected is not null)
            return Result.Failure(
                new Error(
                    "Signature.Request.DocumentRejected",
                    $"'{rejected.Title}' can't be sent: {rejected.RejectionReason} Replace the file and try again."
                )
            );
        if (_documents.Any(document => document.DocumentHashPre is null))
            return Result.Failure(
                new Error("Signature.Request.NoDocumentHash", "Every document must be attached before sending.")
            );
        var outOfRange = FirstFieldBeyondLastPage();
        if (outOfRange is not null)
            return Result.Failure(
                new Error(
                    "Signature.Request.FieldOutsideDocument",
                    $"A field is placed on page {outOfRange.Value.Page}, but '{outOfRange.Value.Title}' has "
                        + $"{outOfRange.Value.PageCount} page(s). Move or remove it before sending."
                )
            );
        if (
            _documents.Any(document =>
                !_signers.Any(signer =>
                    signer.Fields.Any(field =>
                        field.DocumentId == document.Id
                        && field.Kind is SignatureFieldKind.Signature or SignatureFieldKind.Initials
                    )
                )
            )
        )
            return Result.Failure(
                new Error(
                    "Signature.Request.NoSignatureField",
                    "Every document must have at least one Signature or Initials field."
                )
            );
        if (_signers.Any(signer => signer.Fields.Count == 0))
            return Result.Failure(
                new Error(
                    "Signature.Request.SignerWithoutDocument",
                    "Every signer must participate in at least one document."
                )
            );
        return Result.Success();
    }

    // Campos de firmantes y del preparador ubicados en una página que el PDF verificado no tiene.
    private (int Page, string Title, int PageCount)? FirstFieldBeyondLastPage()
    {
        var pages = _signers
            .SelectMany(signer => signer.Fields.Select(field => (field.DocumentId, field.Position.Page)))
            .Concat(_preparerFields.Select(field => (field.DocumentId, field.Position.Page)));

        foreach (var (documentId, page) in pages)
        {
            var document = FindDocumentOrNull(documentId);
            if (document?.PageCount is { } pageCount && page > pageCount)
                return (page, document.Title, pageCount);
        }
        return null;
    }

    private int NextDocumentOrder() => _documents.Count == 0 ? 1 : _documents.Max(document => document.Order) + 1;

    private RequestDocument? FindDocumentOrNull(Guid documentId) =>
        _documents.Find(document => document.Id == documentId);

    private void NormalizeDocumentOrder()
    {
        var ordered = _documents.OrderBy(document => document.Order).ToList();
        for (var index = 0; index < ordered.Count; index++)
            ordered[index].Reorder(index + 1);

        _documents.Clear();
        _documents.AddRange(ordered);
    }

    private bool AllSignersHaveSigned() => _signers.Count > 0 && _signers.All(s => s.Status == SignerStatus.Signed);

    /// <summary>
    /// Quién tiene el turno ahora. Con orden: solo el pendiente de menor <c>Order</c>; sin orden: todos los
    /// pendientes. Es la única regla de turno del agregado: la usan el envío, la firma (para invitar al siguiente),
    /// los recordatorios, el reenvío y las guardas de cada acción del firmante.
    /// </summary>
    public IReadOnlyList<Signer> CurrentTurnSigners()
    {
        var pending = _signers.Where(signer => signer.Status is SignerStatus.Pending or SignerStatus.InProgress);
        if (!RequiresSequentialSigning)
            return pending.ToList();
        return pending.OrderBy(signer => signer.Order).Take(1).ToList();
    }

    public bool IsSignersTurn(Guid signerId) => CurrentTurnSigners().Any(signer => signer.Id == signerId);

    /// <summary>
    /// A quién hay que mandarle la solicitud ahora: los del turno que todavía no tienen enlace. El enlace emitido
    /// (<see cref="Signer.CurrentTokenId"/>) es la marca de "ya invitado", así que invitar es idempotente: si el
    /// handler corre dos veces, la segunda no encuentra a nadie.
    /// </summary>
    public IReadOnlyList<Signer> SignersDueForInvitation() =>
        Status == SignatureRequestStatus.InProgress
            ? CurrentTurnSigners().Where(signer => signer.CurrentTokenId is null).ToList()
            : [];

    /// <summary>Pendientes que ya recibieron su enlace: los únicos a los que se avisa de un rechazo o vencimiento.</summary>
    public IReadOnlyList<Signer> InvitedPendingSigners() =>
        _signers
            .Where(signer =>
                signer.Status is SignerStatus.Pending or SignerStatus.InProgress && signer.CurrentTokenId is not null
            )
            .ToList();

    /// <summary>
    /// Con orden, un firmante sin turno no puede actuar (pedir código, aceptar, verificar, rechazar ni firmar).
    /// Sin esta guarda, un enlace viejo de alguien sin turno podía anular la solicitud de todos.
    /// </summary>
    /// <summary>Pendiente sin turno. Un firmante que ya firmó o rechazó cae en su propio error de estado terminal.</summary>
    private bool IsOutOfTurn(Signer signer) =>
        signer.Status is SignerStatus.Pending or SignerStatus.InProgress && !IsSignersTurn(signer.Id);

    private static Result NotYourTurn() =>
        Result.Failure(
            new Error(
                "Signature.Request.NotYourTurn",
                "This request is sequential and it is not this signer's turn yet."
            )
        );

    /// <summary>
    /// Determina si <paramref name="signer"/> es el próximo pendiente cuando la solicitud
    /// exige firma secuencial. Considera "próximo" al de menor <c>Order</c> que aún no
    /// haya firmado ni rechazado.
    /// </summary>
    private bool IsSignerNextInSequence(Signer signer)
    {
        var next = _signers
            .Where(candidate => candidate.Status is SignerStatus.Pending or SignerStatus.InProgress)
            .OrderBy(candidate => candidate.Order)
            .FirstOrDefault();
        return next is not null && next.Id == signer.Id;
    }

    private bool IsTerminal() =>
        Status
            is SignatureRequestStatus.Completed
                or SignatureRequestStatus.Rejected
                or SignatureRequestStatus.Canceled
                or SignatureRequestStatus.Expired;

    private void TransitionToCompleted(DateTime completedAtUtc)
    {
        Status = SignatureRequestStatus.Completed;
        CompletedAtUtc = completedAtUtc;
        BumpRevocationEpoch();
        Touch();
    }

    private void BumpRevocationEpoch() => RevocationEpoch++;

    private void Touch() => UpdatedAtUtc = DateTime.UtcNow;

    private static string? NormalizeDescription(string? description)
    {
        if (string.IsNullOrWhiteSpace(description))
            return null;
        return description.Trim();
    }
}
