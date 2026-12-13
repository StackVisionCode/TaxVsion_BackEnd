using BuildingBlocks.Domain;
using BuildingBlocks.Results;
using TaxVision.Signature.Domain.Platform;
using TaxVision.Signature.Domain.Requests.ValueObjects;

namespace TaxVision.Signature.Domain.Requests;

/// <summary>
/// Firmante dentro de una <see cref="SignatureRequest"/>. Entidad interna del aggregate
/// root: sólo se crea/muta via métodos del root (<c>AddSigner</c>, <c>RecordSignedBy</c>,
/// <c>RecordRejectionBy</c>, etc.).
///
/// Puede ser cliente registrado del tenant (<see cref="MappedCustomerId"/>) o externo
/// (sólo email + nombre). El matcheo contra <c>CustomerEmailProjection</c> lo hace la
/// capa Application.
/// </summary>
public sealed class Signer : BaseEntity
{
    private readonly List<SignatureField> _fields = [];
    private readonly List<SignerVerificationChallenge> _challenges = [];
    private readonly List<SignedFieldValue> _fieldValues = [];
    private readonly List<SignerDocumentView> _documentViews = [];
    private readonly List<SignerDocumentCompletion> _documentCompletions = [];

    private Signer() { }

    public Guid SignatureRequestId { get; private set; }
    public SignerEmail Email { get; private set; } = default!;
    public SignerFullName FullName { get; private set; } = default!;

    /// <summary>Teléfono opcional del firmante (necesario para SMS/WhatsApp OTP).</summary>
    public SignerPhoneNumber? PhoneNumber { get; private set; }

    /// <summary>Vinculación opcional a un cliente registrado (matcheo por email).</summary>
    public Guid? MappedCustomerId { get; private set; }

    /// <summary>Orden 1-indexado. Sólo aplica cuando la solicitud es secuencial.</summary>
    public int Order { get; private set; }

    /// <summary>Idioma del firmante para los correos ("Es" | "En"). Default "En".</summary>
    public string Language { get; private set; } = "En";

    /// <summary>
    /// Verificación de identidad que el firmante DEBE completar antes de firmar (OTP por
    /// SMS/Email/WhatsApp). <c>null</c> = sin verificación adicional. El PIN del preparer es
    /// un gate aparte a nivel de la solicitud (<c>RequiresPractitionerPin</c>), así que este
    /// campo nunca es <see cref="SignerVerificationMethod.PractitionerPin"/>.
    /// </summary>
    public SignerVerificationMethod? RequiredVerificationMethod { get; private set; }

    /// <summary>
    /// jti del último token de firma emitido para este firmante. Permite revocar el enlace
    /// anterior al reenviar la invitación: el <c>RevocationEpoch</c> vive a nivel de la request y
    /// mataría los tokens de TODOS los firmantes, así que la revocación por-firmante se hace por jti.
    /// </summary>
    public string? CurrentTokenId { get; private set; }

    public SignerStatus Status { get; private set; }
    public DateTime? SignedAtUtc { get; private set; }
    public DateTime? RejectedAtUtc { get; private set; }
    public string? RejectReason { get; private set; }
    public string? ClientIp { get; private set; }
    public string? UserAgent { get; private set; }

    /// <summary>
    /// F7 — timestamp de la primera vez que el aggregate decidió emitir la copia parcial para
    /// este firmante. Idempotente: si ya tiene valor, no se vuelve a enganchar.
    /// </summary>
    public DateTime? PartialCopyRequestedAtUtc { get; private set; }

    /// <summary>F7 — cuando el consumer terminó de subir el PDF a CloudStorage.</summary>
    public DateTime? PartialCopySentAtUtc { get; private set; }

    /// <summary>F7 — FileId del PDF rendeado (para que el preparador también lo pueda descargar).</summary>
    public Guid? PartialCopyFileId { get; private set; }

    /// <summary>F7 — motivo del último fallo. Null si no falló o ya quedó entregado.</summary>
    public string? PartialCopyFailureReason { get; private set; }

    /// <summary>Marca si el firmante ya aceptó el disclosure/consent (aplica cuando la solicitud lo exige).</summary>
    public bool HasAcceptedConsent { get; private set; }
    public DateTime? ConsentAcceptedAtUtc { get; private set; }

    /// <summary>Timestamp de la primera apertura del enlace público por el firmante (audit trail).</summary>
    public DateTime? FirstViewedAtUtc { get; private set; }

    /// <summary>Método de captura de la firma (Typed/Drawn/Uploaded). <c>null</c> hasta que el firmante firme.</summary>
    public SignatureCaptureMethod? CaptureMethod { get; private set; }

    /// <summary>Nombre tecleado por el firmante (aplica cuando <see cref="CaptureMethod"/> = Typed).</summary>
    public string? TypedName { get; private set; }

    /// <summary>FileId en CloudStorage de la imagen dibujada o subida (aplica cuando Drawn/Uploaded).</summary>
    public Guid? SignatureImageFileId { get; private set; }

    /// <summary>Indica que el firmante superó el reto de PIN (si la solicitud lo exige).</summary>
    public bool IsPinVerified { get; private set; }
    public DateTime? PinVerifiedAtUtc { get; private set; }

    /// <summary>Intentos fallidos consecutivos de PIN. Se resetea tras un lock que expira.</summary>
    public int PinFailedAttempts { get; private set; }

    /// <summary>Si != null y &gt; <c>now</c>, el firmante está bloqueado hasta esta fecha.</summary>
    public DateTime? PinLockedUntilUtc { get; private set; }

    /// <summary>Vista de sólo lectura de los campos del firmante.</summary>
    public IReadOnlyList<SignatureField> Fields => _fields.AsReadOnly();

    /// <summary>Vista de sólo lectura de los challenges de verificación del firmante.</summary>
    public IReadOnlyList<SignerVerificationChallenge> Challenges => _challenges.AsReadOnly();

    /// <summary>Vista de sólo lectura de los valores que el firmante escribió en sus campos de texto.</summary>
    public IReadOnlyList<SignedFieldValue> FieldValues => _fieldValues.AsReadOnly();

    /// <summary>First-view evidence keyed by document.</summary>
    public IReadOnlyList<SignerDocumentView> DocumentViews => _documentViews.AsReadOnly();

    /// <summary>Durable completion and partial-copy state keyed by document.</summary>
    public IReadOnlyList<SignerDocumentCompletion> DocumentCompletions => _documentCompletions.AsReadOnly();

    /// <summary><c>true</c> si el firmante ya completó exitosamente el método indicado.</summary>
    public bool HasCompletedVerification(SignerVerificationMethod method) =>
        method switch
        {
            SignerVerificationMethod.PractitionerPin => IsPinVerified,
            _ => _challenges.Any(c => c.Method == method && c.IsConsumed),
        };

    // ------------------------------------------------------------------
    // Factory: llamado por el aggregate root únicamente.
    // ------------------------------------------------------------------

    internal static Result<Signer> Create(
        Guid requestId,
        SignerEmail email,
        SignerFullName fullName,
        Guid? mappedCustomerId,
        int order,
        SignerPhoneNumber? phoneNumber = null,
        string? language = null,
        SignerVerificationMethod? requiredVerificationMethod = null
    )
    {
        if (requestId == Guid.Empty)
            return Result.Failure<Signer>(new Error("Signature.Signer.Request", "SignatureRequestId is required."));

        ArgumentNullException.ThrowIfNull(email);
        ArgumentNullException.ThrowIfNull(fullName);

        if (order < 1)
            return Result.Failure<Signer>(new Error("Signature.Signer.Order", "Signer order must be >= 1."));

        var methodCheck = CheckVerificationMethod(requiredVerificationMethod);
        if (methodCheck.IsFailure)
            return Result.Failure<Signer>(methodCheck.Error);

        return Result.Success(
            new Signer
            {
                Id = Guid.NewGuid(),
                SignatureRequestId = requestId,
                Email = email,
                FullName = fullName,
                PhoneNumber = phoneNumber,
                MappedCustomerId = mappedCustomerId,
                Order = order,
                Language = NormalizeLanguage(language),
                RequiredVerificationMethod = requiredVerificationMethod,
                Status = SignerStatus.Pending,
            }
        );
    }

    // El PIN es de la solicitud, no del firmante. KBA no tiene proveedor (SP-21): no se ofrece.
    private static Result CheckVerificationMethod(SignerVerificationMethod? method) =>
        method switch
        {
            SignerVerificationMethod.PractitionerPin => Result.Failure(
                new Error(
                    "Signature.Signer.VerificationMethod",
                    "PractitionerPin is a request-level gate, not a per-signer verification method."
                )
            ),
            SignerVerificationMethod.KbaQuiz => Result.Failure(
                new Error(
                    "Signature.Signer.VerificationMethod",
                    "Knowledge-based verification is not available. Use an email, SMS or WhatsApp code."
                )
            ),
            _ => Result.Success(),
        };

    /// <summary>Normaliza a "Es" | "En"; cualquier otra cosa cae a "En".</summary>
    private static string NormalizeLanguage(string? candidate) =>
        candidate?.Trim().ToLowerInvariant() switch
        {
            "es" => "Es",
            _ => "En",
        };

    internal Result SetPhoneNumber(SignerPhoneNumber? phoneNumber)
    {
        EnsurePending();
        PhoneNumber = phoneNumber;
        return Result.Success();
    }

    /// <summary>Fija (o quita con <c>null</c>) el método de verificación requerido. Solo en Pending.</summary>
    internal Result SetRequiredVerificationMethod(SignerVerificationMethod? method)
    {
        var methodCheck = CheckVerificationMethod(method);
        if (methodCheck.IsFailure)
            return methodCheck;

        EnsurePending();
        RequiredVerificationMethod = method;
        return Result.Success();
    }

    /// <summary>
    /// Registra el jti del token recién emitido y devuelve el anterior (o <c>null</c>) para que el
    /// caller pueda revocarlo. No cambia el estado de negocio del firmante.
    /// </summary>
    internal string? RotateCurrentToken(string tokenId)
    {
        var previous = CurrentTokenId;
        CurrentTokenId = tokenId;
        return previous;
    }

    // ------------------------------------------------------------------
    // Mutaciones específicas — cada una una sola regla.
    // ------------------------------------------------------------------

    internal Result Reorder(int newOrder)
    {
        if (newOrder < 1)
            return Result.Failure(new Error("Signature.Signer.Order", "Signer order must be >= 1."));

        Order = newOrder;
        return Result.Success();
    }

    internal Result RenameFullName(SignerFullName newFullName)
    {
        ArgumentNullException.ThrowIfNull(newFullName);
        EnsurePending();
        FullName = newFullName;
        return Result.Success();
    }

    internal Result MapToRegisteredCustomer(Guid customerId)
    {
        if (customerId == Guid.Empty)
            return Result.Failure(new Error("Signature.Signer.Customer", "CustomerId is required."));

        EnsurePending();
        MappedCustomerId = customerId;
        return Result.Success();
    }

    internal Result UnmapRegisteredCustomer()
    {
        EnsurePending();
        MappedCustomerId = null;
        return Result.Success();
    }

    internal Result AddField(SignatureField field)
    {
        ArgumentNullException.ThrowIfNull(field);

        if (field.SignerId != Id)
            return Result.Failure(
                new Error("Signature.Signer.FieldOwnership", "Field does not belong to this signer.")
            );

        EnsurePending();
        _fields.Add(field);
        return Result.Success();
    }

    internal Result RemoveField(Guid fieldId)
    {
        EnsurePending();
        var field = _fields.Find(f => f.Id == fieldId);
        if (field is null)
            return Result.Failure(new Error("Signature.Signer.FieldMissing", "Field not found for this signer."));

        _fields.Remove(field);
        return Result.Success();
    }

    internal int RemoveFieldsForDocument(Guid documentId)
    {
        EnsurePending();
        return _fields.RemoveAll(field => field.DocumentId == documentId);
    }

    /// <summary>
    /// Ancla los valores que el firmante escribió en sus campos <c>Text</c> (P4). Valida, campo
    /// por campo, que cada <c>FieldId</c> pertenezca a este firmante y sea de tipo <c>Text</c>
    /// (rechaza valores para campos no-texto), normaliza el texto vía
    /// <see cref="SignatureFieldValue"/>, y exige que todo campo <c>Text</c> requerido tenga
    /// valor. Reemplaza cualquier captura previa (idempotente antes de firmar). Los opcionales
    /// vacíos simplemente no se guardan.
    /// </summary>
    internal Result CaptureFieldValues(
        IReadOnlyList<Guid> documentIds,
        IReadOnlyList<SignerFieldValueInput> inputs,
        DateTime capturedAtUtc
    )
    {
        ArgumentNullException.ThrowIfNull(documentIds);
        ArgumentNullException.ThrowIfNull(inputs);
        var canAct = CheckActive();
        if (canAct.IsFailure)
            return canAct;

        var selectedDocumentIds = documentIds.ToHashSet();
        if (selectedDocumentIds.Count == 0 || selectedDocumentIds.Contains(Guid.Empty))
            return Result.Failure(
                new Error("Signature.FieldValue.DocumentsRequired", "At least one valid DocumentId is required.")
            );

        var textFields = _fields
            .Where(field => selectedDocumentIds.Contains(field.DocumentId) && field.Kind == SignatureFieldKind.Text)
            .ToList();
        var captured = new List<SignedFieldValue>();
        var seenFieldIds = new HashSet<Guid>();

        foreach (var input in inputs)
        {
            var field = _fields.Find(candidate => candidate.Id == input.FieldId);
            if (field is null)
                return Result.Failure(
                    new Error("Signature.FieldValue.FieldMissing", "A submitted field does not belong to this signer.")
                );
            if (!selectedDocumentIds.Contains(field.DocumentId))
                return Result.Failure(
                    new Error(
                        "Signature.FieldValue.DocumentMismatch",
                        "A submitted field does not belong to the selected documents."
                    )
                );
            if (field.Kind != SignatureFieldKind.Text)
                return Result.Failure(
                    new Error("Signature.FieldValue.NotText", "Values can only be captured for text fields.")
                );
            if (!seenFieldIds.Add(field.Id))
                return Result.Failure(
                    new Error("Signature.FieldValue.Duplicate", "A field received more than one value.")
                );

            if (string.IsNullOrWhiteSpace(input.Value))
                continue;

            var valueResult = SignatureFieldValue.Create(input.Value);
            if (valueResult.IsFailure)
                return Result.Failure(valueResult.Error);

            captured.Add(SignedFieldValue.Create(Id, field.Id, valueResult.Value, capturedAtUtc));
        }

        var missingRequired = textFields.Any(field =>
            field.IsRequired && !captured.Any(value => value.FieldId == field.Id)
        );
        if (missingRequired)
            return Result.Failure(
                new Error("Signature.FieldValue.RequiredMissing", "A required text field was left blank.")
            );

        var selectedFieldIds = _fields
            .Where(field => selectedDocumentIds.Contains(field.DocumentId))
            .Select(field => field.Id)
            .ToHashSet();
        _fieldValues.RemoveAll(value => selectedFieldIds.Contains(value.FieldId));
        _fieldValues.AddRange(captured);
        return Result.Success();
    }

    [Obsolete("Pass the selected DocumentIds explicitly for multi-document requests.")]
    internal Result CaptureFieldValues(IReadOnlyList<SignerFieldValueInput> inputs, DateTime capturedAtUtc) =>
        CaptureFieldValues(_fields.Select(field => field.DocumentId).Distinct().ToList(), inputs, capturedAtUtc);

    internal Result<IReadOnlyList<Guid>> CompleteDocuments(
        IReadOnlyList<Guid> documentIds,
        IReadOnlyCollection<Guid> participatingDocumentIds,
        DateTime completedAtUtc,
        SignatureCaptureMethod method,
        string? typedName,
        Guid? signatureImageFileId,
        string? clientIp,
        string? userAgent
    )
    {
        ArgumentNullException.ThrowIfNull(documentIds);
        ArgumentNullException.ThrowIfNull(participatingDocumentIds);

        var selected = documentIds.Distinct().ToList();
        if (selected.Count == 0 || selected.Contains(Guid.Empty))
            return Result.Failure<IReadOnlyList<Guid>>(
                new Error("Signature.Signer.DocumentsRequired", "At least one valid DocumentId is required.")
            );

        if (
            Status == SignerStatus.Signed
            && selected.All(documentId => _documentCompletions.Any(item => item.DocumentId == documentId))
        )
            return Result.Success<IReadOnlyList<Guid>>([]);

        var canAct = CheckActive();
        if (canAct.IsFailure)
            return Result.Failure<IReadOnlyList<Guid>>(canAct.Error);

        var participating = participatingDocumentIds.ToHashSet();
        if (selected.Any(documentId => !participating.Contains(documentId)))
            return Result.Failure<IReadOnlyList<Guid>>(
                new Error(
                    "Signature.Signer.DocumentNotAssigned",
                    "The signer cannot complete a document where no fields are assigned."
                )
            );

        var effectiveTypedName =
            method == SignatureCaptureMethod.Typed && string.IsNullOrWhiteSpace(typedName) ? FullName.Value : typedName;
        var evidenceValidation = ValidateCaptureEvidence(method, effectiveTypedName, signatureImageFileId);
        if (evidenceValidation.IsFailure)
            return Result.Failure<IReadOnlyList<Guid>>(evidenceValidation.Error);

        var newlyCompleted = new List<Guid>();
        foreach (var documentId in selected)
        {
            if (_documentCompletions.Any(completion => completion.DocumentId == documentId))
                continue;

            var created = SignerDocumentCompletion.Create(Id, documentId, completedAtUtc);
            if (created.IsFailure)
                return Result.Failure<IReadOnlyList<Guid>>(created.Error);

            _documentCompletions.Add(created.Value);
            newlyCompleted.Add(documentId);
        }

        CaptureMethod = method;
        TypedName = method == SignatureCaptureMethod.Typed ? effectiveTypedName?.Trim() : null;
        SignatureImageFileId = signatureImageFileId ?? SignatureImageFileId;
        ClientIp = TruncateIp(clientIp) ?? ClientIp;
        UserAgent = TruncateUserAgent(userAgent) ?? UserAgent;

        if (participating.All(documentId => _documentCompletions.Any(item => item.DocumentId == documentId)))
        {
            Status = SignerStatus.Signed;
            SignedAtUtc = completedAtUtc;
        }
        else
        {
            Status = SignerStatus.InProgress;
        }

        return Result.Success<IReadOnlyList<Guid>>(newlyCompleted);
    }

    /// <summary>Marca al firmante como Signed. Idempotente.</summary>
    internal Result RecordSigned(DateTime signedAtUtc, string? clientIp, string? userAgent) =>
        RecordSigned(
            signedAtUtc,
            SignatureCaptureMethod.Typed,
            typedName: FullName.Value,
            signatureImageFileId: null,
            clientIp,
            userAgent
        );

    /// <summary>
    /// Marca al firmante como Signed capturando además la evidencia del método
    /// (typed name o FileId de imagen dibujada/subida). Regla P-24: cuando el método es
    /// Drawn/Uploaded es obligatorio proveer <paramref name="signatureImageFileId"/>;
    /// cuando es Typed es obligatorio proveer <paramref name="typedName"/>.
    /// </summary>
    internal Result RecordSigned(
        DateTime signedAtUtc,
        SignatureCaptureMethod method,
        string? typedName,
        Guid? signatureImageFileId,
        string? clientIp,
        string? userAgent
    )
    {
        if (Status == SignerStatus.Signed)
            return Result.Success();

        // Default para el flujo legacy (staff que firma sin especificar método): si el
        // método es Typed y no vino nombre explícito, se toma del propio signer.
        var effectiveTypedName =
            method == SignatureCaptureMethod.Typed && string.IsNullOrWhiteSpace(typedName) ? FullName.Value : typedName;

        var evidenceValidation = ValidateCaptureEvidence(method, effectiveTypedName, signatureImageFileId);
        if (evidenceValidation.IsFailure)
            return evidenceValidation;

        EnsurePending();
        Status = SignerStatus.Signed;
        SignedAtUtc = signedAtUtc;
        CaptureMethod = method;
        TypedName = method == SignatureCaptureMethod.Typed ? effectiveTypedName?.Trim() : null;
        // La imagen se guarda en CUALQUIER método: Drawn/Uploaded la exigen, y Typed también la lleva
        // cuando el frontend rasteriza el nombre tecleado a PNG — así el sellado embebe SIEMPRE una imagen
        // real de la firma (no tipografía). Null para el flujo legacy de staff que firma Typed sin imagen.
        SignatureImageFileId = signatureImageFileId;
        ClientIp = TruncateIp(clientIp);
        UserAgent = TruncateUserAgent(userAgent);
        return Result.Success();
    }

    private static Result ValidateCaptureEvidence(
        SignatureCaptureMethod method,
        string? typedName,
        Guid? signatureImageFileId
    )
    {
        if (method == SignatureCaptureMethod.Typed && string.IsNullOrWhiteSpace(typedName))
            return Result.Failure(
                new Error("Signature.Signer.TypedNameRequired", "Typed name is required for Typed method.")
            );
        if (method is SignatureCaptureMethod.Drawn or SignatureCaptureMethod.Uploaded)
        {
            if (signatureImageFileId is null || signatureImageFileId == Guid.Empty)
                return Result.Failure(
                    new Error(
                        "Signature.Signer.SignatureImageRequired",
                        "Signature image FileId is required for Drawn/Uploaded method."
                    )
                );
        }
        return Result.Success();
    }

    /// <summary>Marca al firmante como Rejected con motivo opcional.</summary>
    internal Result RecordRejected(DateTime rejectedAtUtc, string? reason, string? clientIp, string? userAgent)
    {
        var canAct = CheckActive();
        if (canAct.IsFailure)
            return canAct;
        Status = SignerStatus.Rejected;
        RejectedAtUtc = rejectedAtUtc;
        RejectReason = TruncateReason(reason);
        ClientIp = TruncateIp(clientIp);
        UserAgent = TruncateUserAgent(userAgent);
        return Result.Success();
    }

    /// <summary>
    /// Registra la aceptación del consent form. Idempotente: si ya aceptó, no hace nada.
    /// </summary>
    internal Result RecordConsentAcceptance(DateTime acceptedAtUtc, string? clientIp, string? userAgent)
    {
        if (HasAcceptedConsent)
            return Result.Success();

        var canAct = CheckPending();
        if (canAct.IsFailure)
            return canAct;
        HasAcceptedConsent = true;
        ConsentAcceptedAtUtc = acceptedAtUtc;
        ClientIp = TruncateIp(clientIp);
        UserAgent = TruncateUserAgent(userAgent);
        return Result.Success();
    }

    /// <summary>
    /// Marca la primera apertura del enlace por el firmante. Idempotente: solo se
    /// asigna en la primera invocación (para trazabilidad histórica).
    /// </summary>
    internal void RecordFirstView(DateTime viewedAtUtc, string? clientIp, string? userAgent)
    {
        if (FirstViewedAtUtc is not null)
            return;

        FirstViewedAtUtc = viewedAtUtc;
        if (ClientIp is null)
            ClientIp = TruncateIp(clientIp);
        if (UserAgent is null)
            UserAgent = TruncateUserAgent(userAgent);
    }

    /// <summary>Nombre que reemplaza al del cliente borrado.</summary>
    public const string ErasedFullName = "Deleted client";

    /// <summary>
    /// PB-07: quita nombre, correo, teléfono, nombre tecleado, IP, user agent y motivo de rechazo, y anula el enlace
    /// de firma. Devuelve false si ya estaba anonimizado.
    /// </summary>
    internal bool EraseCustomerData()
    {
        var erasedEmail = SignerEmail.Create($"deleted-{Id:N}@erased.invalid").Value;
        if (Email == erasedEmail)
            return false;

        Email = erasedEmail;
        FullName = SignerFullName.Create(ErasedFullName).Value;
        PhoneNumber = null;
        TypedName = null;
        ClientIp = null;
        UserAgent = null;
        RejectReason = null;
        CurrentTokenId = null;
        return true;
    }

    /// <summary>Records the first PDF view for one document. Idempotent per document.</summary>
    internal Result RecordDocumentFirstView(Guid documentId, DateTime viewedAtUtc, string? clientIp, string? userAgent)
    {
        if (_documentViews.Any(view => view.DocumentId == documentId))
            return Result.Success();

        var created = SignerDocumentView.Create(Id, documentId, viewedAtUtc);
        if (created.IsFailure)
            return Result.Failure(created.Error);

        _documentViews.Add(created.Value);
        if (ClientIp is null)
            ClientIp = TruncateIp(clientIp);
        if (UserAgent is null)
            UserAgent = TruncateUserAgent(userAgent);
        return Result.Success();
    }

    internal void RemoveDocumentView(Guid documentId) =>
        _documentViews.RemoveAll(view => view.DocumentId == documentId);

    internal void RemoveDocumentCompletion(Guid documentId) =>
        _documentCompletions.RemoveAll(completion => completion.DocumentId == documentId);

    internal IReadOnlyList<Guid> MarkDocumentPartialCopiesRequested(
        IReadOnlyCollection<Guid> documentIds,
        DateTime requestedAtUtc
    )
    {
        var marked = new List<Guid>();
        foreach (var completion in _documentCompletions.Where(item => documentIds.Contains(item.DocumentId)))
        {
            if (completion.MarkPartialCopyRequested(requestedAtUtc))
                marked.Add(completion.DocumentId);
        }

        // F8-fix: espeja al nivel del Signer para que la UI (y el badge "Copy sent to…") lea el estado
        // sin tener que agregar per-doc. MarkPartialCopyRequested es idempotente.
        if (marked.Count > 0)
            MarkPartialCopyRequested(requestedAtUtc);

        return marked;
    }

    internal void MarkDocumentPartialCopySent(Guid documentId, Guid fileId, DateTime sentAtUtc)
    {
        FindDocumentCompletion(documentId).MarkPartialCopySent(fileId, sentAtUtc);
        MarkPartialCopySent(fileId, sentAtUtc);
    }

    internal void MarkDocumentPartialCopyFailed(Guid documentId, string reason)
    {
        FindDocumentCompletion(documentId).MarkPartialCopyFailed(reason);
        MarkPartialCopyFailed(reason);
    }

    // ------------------------------------------------------------------
    // Practitioner PIN — cada regla en su método
    // ------------------------------------------------------------------

    /// <summary>
    /// <c>true</c> si el firmante está bloqueado por intentos fallidos en el instante
    /// <paramref name="now"/>. Se auto-libera cuando pasa <see cref="PinLockedUntilUtc"/>.
    /// </summary>
    public bool IsPinLockedAt(DateTime now) => PinLockedUntilUtc is not null && PinLockedUntilUtc > now;

    /// <summary>Registra un intento exitoso: quedan sellados el timestamp y se limpian los contadores.</summary>
    internal Result RecordPinVerified(DateTime verifiedAtUtc, string? clientIp, string? userAgent)
    {
        if (IsPinVerified)
            return Result.Success();

        var canAct = CheckPending();
        if (canAct.IsFailure)
            return canAct;
        IsPinVerified = true;
        PinVerifiedAtUtc = verifiedAtUtc;
        PinFailedAttempts = 0;
        PinLockedUntilUtc = null;
        ClientIp = TruncateIp(clientIp) ?? ClientIp;
        UserAgent = TruncateUserAgent(userAgent) ?? UserAgent;
        return Result.Success();
    }

    /// <summary>
    /// Código de verificación correcto (correo/SMS): guarda desde dónde se hizo. No toca el PIN ni sus
    /// contadores, para que pasar el código no regale intentos de PIN (SP-04).
    /// </summary>
    internal void RecordChallengePassed(string? clientIp, string? userAgent)
    {
        ClientIp = TruncateIp(clientIp) ?? ClientIp;
        UserAgent = TruncateUserAgent(userAgent) ?? UserAgent;
    }

    /// <summary>
    /// Incrementa el contador de intentos fallidos. Al llegar a los intentos de la plataforma bloquea al
    /// firmante el tiempo que ella fija. El bloqueo NO impide la firma automáticamente — lo controla el
    /// aggregate en <c>VerifySignerWithPin</c>.
    /// </summary>
    internal Result RecordPinFailedAttempt(
        DateTime attemptedAtUtc,
        string? clientIp,
        string? userAgent,
        VerificationPolicy policy
    )
    {
        var canAct = CheckPending();
        if (canAct.IsFailure)
            return canAct;

        // Si el lock previo ya expiró, reseteamos antes de contar el intento actual.
        if (PinLockedUntilUtc is not null && PinLockedUntilUtc <= attemptedAtUtc)
        {
            PinFailedAttempts = 0;
            PinLockedUntilUtc = null;
        }

        PinFailedAttempts++;
        ClientIp = TruncateIp(clientIp) ?? ClientIp;
        UserAgent = TruncateUserAgent(userAgent) ?? UserAgent;

        if (PinFailedAttempts >= policy.MaxAttempts)
            PinLockedUntilUtc = attemptedAtUtc.Add(policy.LockDuration);

        return Result.Success();
    }

    // ------------------------------------------------------------------
    // Verification challenges genéricos (SMS/Email/WhatsApp/KBA)
    // ------------------------------------------------------------------

    /// <summary>Retorna el último challenge activo (no consumido, no expirado) del método dado.</summary>
    public SignerVerificationChallenge? CurrentChallengeFor(SignerVerificationMethod method, DateTime now) =>
        _challenges
            .Where(c => c.Method == method && c.IsActiveAt(now))
            .OrderByDescending(c => c.IssuedAtUtc)
            .FirstOrDefault();

    /// <summary>Añade un nuevo challenge y desactiva cualquier anterior activo del mismo método.</summary>
    internal Result AttachChallenge(SignerVerificationChallenge challenge, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(challenge);
        if (challenge.SignerId != Id)
            return Result.Failure(
                new Error("Signature.Signer.ChallengeOwnership", "Challenge does not belong to this signer.")
            );

        var canAct = CheckPending();
        if (canAct.IsFailure)
            return canAct;
        InvalidatePreviousChallengesOf(challenge.Method, now);
        _challenges.Add(challenge);
        return Result.Success();
    }

    /// <summary>Marca el challenge como consumido. El firmante queda verificado en ese método.</summary>
    internal Result ConsumeChallenge(SignerVerificationChallenge challenge, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(challenge);
        var canAct = CheckPending();
        if (canAct.IsFailure)
            return canAct;
        challenge.MarkConsumed(now);
        return Result.Success();
    }

    private void InvalidatePreviousChallengesOf(SignerVerificationMethod method, DateTime now)
    {
        foreach (var existing in _challenges)
        {
            if (existing.Method == method && existing.IsActiveAt(now))
                existing.MarkConsumed(now);
        }
    }

    /// <summary>Marca al firmante como Expired cuando la solicitud completa expira.</summary>
    internal Result RecordExpired()
    {
        if (Status is SignerStatus.Signed or SignerStatus.Rejected)
            return Result.Success();

        Status = SignerStatus.Expired;
        return Result.Success();
    }

    /// <summary>F7 — idempotente: solo setea la primera vez. Devuelve true si fue el primer enganche.</summary>
    internal bool MarkPartialCopyRequested(DateTime requestedAtUtc)
    {
        if (PartialCopyRequestedAtUtc is not null)
            return false;
        PartialCopyRequestedAtUtc = requestedAtUtc;
        return true;
    }

    /// <summary>F7 — el consumer registra que la copia se rendeó y subió a CloudStorage.</summary>
    internal void MarkPartialCopySent(Guid fileId, DateTime sentAtUtc)
    {
        PartialCopyFileId = fileId;
        PartialCopySentAtUtc = sentAtUtc;
        PartialCopyFailureReason = null;
    }

    /// <summary>F7 — el consumer registra el motivo del último fallo.</summary>
    internal void MarkPartialCopyFailed(string reason) => PartialCopyFailureReason = reason;

    // ------------------------------------------------------------------
    // Helpers privados
    // ------------------------------------------------------------------

    // Alcanzables desde el enlace público: quien ya firmó lo conserva mientras la solicitud sigue en curso.
    private Result CheckPending() => Status == SignerStatus.Pending ? Result.Success() : Terminal();

    private Result CheckActive() =>
        Status is SignerStatus.Pending or SignerStatus.InProgress ? Result.Success() : Terminal();

    private static Result Terminal() =>
        Result.Failure(new Error("Signature.Signer.Terminal", "This signer can no longer act on this request."));

    // Invariantes de edición en Draft: ningún camino de usuario llega con el firmante en estado terminal.
    private void EnsurePending()
    {
        if (Status != SignerStatus.Pending)
            throw new InvalidOperationException($"Signer {Id} is in terminal status {Status} and cannot be modified.");
    }

    private void EnsureActive()
    {
        if (Status is not (SignerStatus.Pending or SignerStatus.InProgress))
            throw new InvalidOperationException($"Signer {Id} is in terminal status {Status} and cannot be modified.");
    }

    private SignerDocumentCompletion FindDocumentCompletion(Guid documentId) =>
        _documentCompletions.FirstOrDefault(completion => completion.DocumentId == documentId)
        ?? throw new InvalidOperationException($"Document {documentId} is not completed by signer {Id}.");

    private static string? TruncateIp(string? ip) =>
        string.IsNullOrWhiteSpace(ip) ? null
        : ip.Trim() is { Length: > 45 } trimmed ? trimmed[..45]
        : ip.Trim();

    private static string? TruncateUserAgent(string? userAgent) =>
        string.IsNullOrWhiteSpace(userAgent) ? null
        : userAgent.Trim() is { Length: > 500 } trimmed ? trimmed[..500]
        : userAgent.Trim();

    private static string? TruncateReason(string? reason) =>
        string.IsNullOrWhiteSpace(reason) ? null
        : reason.Trim() is { Length: > 2000 } trimmed ? trimmed[..2000]
        : reason.Trim();
}
