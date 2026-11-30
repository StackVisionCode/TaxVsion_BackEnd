using BuildingBlocks.Domain;
using BuildingBlocks.Results;
using TaxVision.Signature.Domain.Requests.ValueObjects;

namespace TaxVision.Signature.Domain.Requests;

/// <summary>
/// Documento que forma parte de una solicitud de firma. Su ciclo de vida se controla
/// exclusivamente desde <see cref="SignatureRequest"/>.
/// </summary>
public sealed class RequestDocument : BaseEntity
{
    public const int MaxTitleLength = 200;
    public const int MaxNoteLength = 500;

    private RequestDocument() { }

    public Guid SignatureRequestId { get; private set; }
    public int Order { get; private set; }
    public string Title { get; private set; } = default!;
    public Guid OriginalFileId { get; private set; }
    public DocumentHash? DocumentHashPre { get; private set; }
    public Guid? SealedFileId { get; private set; }
    public Guid? CertificateFileId { get; private set; }
    public DocumentHash? DocumentHashPost { get; private set; }
    public DateTime? SealedAtUtc { get; private set; }

    /// <summary>Nivel real del sello; <c>null</c> en documentos sellados antes de registrarlo.</summary>
    public SealLevel? SealLevel { get; private set; }

    /// <summary>Pie aplicado al sellar; <c>null</c> en documentos sellados antes de registrarlo.</summary>
    public FooterMode? AppliedFooterMode { get; private set; }

    /// <summary>Páginas que quedaron sin pie por la salvaguarda de contenido.</summary>
    public int? FooterSkippedPages { get; private set; }

    /// <summary>Pie elegido para este documento (a mano o copiado de la plantilla); <c>null</c> = heredar.</summary>
    public FooterMode? FooterMode { get; private set; }

    /// <summary>Formulario oficial que detectó el servidor al verificar el original; <c>null</c> = ninguno.</summary>
    public OfficialFormHint? FormHint { get; private set; }
    public string? Note { get; private set; }

    /// <summary>
    /// F9 — número de páginas del PDF cargado. Se usa al reemplazar el documento para decidir si
    /// las coordenadas normalizadas de los campos siguen siendo válidas. `null` para registros
    /// anteriores a F9 que no reportaron el conteo. Al verificarse lo reemplaza el conteo del servidor.
    /// </summary>
    public int? PageCount { get; private set; }

    /// <summary>Revisión del PDF en el servidor; solo <see cref="DocumentVerificationStatus.Verified"/> se envía.</summary>
    public DocumentVerificationStatus VerificationStatus { get; private set; }
    public string? RejectionCode { get; private set; }
    public string? RejectionReason { get; private set; }

    internal static Result<RequestDocument> Create(
        Guid tenantId,
        Guid requestId,
        int order,
        string title,
        Guid originalFileId,
        string? note,
        int? pageCount = null,
        FooterMode? footerMode = null
    )
    {
        if (tenantId == Guid.Empty)
            return Result.Failure<RequestDocument>(new Error("Signature.Document.Tenant", "TenantId is required."));
        if (requestId == Guid.Empty)
            return Result.Failure<RequestDocument>(
                new Error("Signature.Document.Request", "SignatureRequestId is required.")
            );
        if (originalFileId == Guid.Empty)
            return Result.Failure<RequestDocument>(
                new Error("Signature.Document.OriginalFile", "OriginalFileId is required.")
            );

        var titleResult = NormalizeTitle(title);
        if (titleResult.IsFailure)
            return Result.Failure<RequestDocument>(titleResult.Error);
        if (order < 1)
            return Result.Failure<RequestDocument>(
                new Error("Signature.Document.Order", "Document order must be greater than or equal to 1.")
            );

        var normalizedNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (normalizedNote is { Length: > MaxNoteLength })
            return Result.Failure<RequestDocument>(
                new Error("Signature.Document.Note", $"Document note cannot exceed {MaxNoteLength} characters.")
            );

        if (pageCount is <= 0)
            return Result.Failure<RequestDocument>(
                new Error("Signature.Document.PageCount", "PageCount must be greater than zero when provided.")
            );

        return Result.Success(
            new RequestDocument
            {
                Id = Guid.NewGuid(),
                SignatureRequestId = requestId,
                Order = order,
                Title = titleResult.Value,
                OriginalFileId = originalFileId,
                Note = normalizedNote,
                PageCount = pageCount,
                FooterMode = footerMode,
            }
        );
    }

    internal Result MarkVerified(VerifiedDocument verified)
    {
        ArgumentNullException.ThrowIfNull(verified);
        DocumentHashPre = verified.Hash;
        PageCount = verified.PageCount;
        FormHint = verified.FormHint;
        VerificationStatus = DocumentVerificationStatus.Verified;
        RejectionCode = null;
        RejectionReason = null;
        return Result.Success();
    }

    internal Result MarkRejected(DocumentRejection rejection)
    {
        ArgumentNullException.ThrowIfNull(rejection);
        DocumentHashPre = null;
        VerificationStatus = DocumentVerificationStatus.Rejected;
        RejectionCode = rejection.Code;
        RejectionReason = rejection.Reason;
        return Result.Success();
    }

    internal Result MarkSealed(
        Guid sealedFileId,
        DocumentHash hashPost,
        DateTime nowUtc,
        SealLevel? sealLevel,
        FooterMode? appliedFooterMode,
        int? footerSkippedPages
    )
    {
        ArgumentNullException.ThrowIfNull(hashPost);
        if (sealedFileId == Guid.Empty)
            return Result.Failure(new Error("Signature.Document.SealedFile", "SealedFileId is required."));
        if (footerSkippedPages is < 0)
            return Result.Failure(
                new Error("Signature.Document.FooterSkippedPages", "Skipped footer pages cannot be negative.")
            );

        if (SealedFileId == sealedFileId && DocumentHashPost == hashPost)
            return Result.Success();

        SealedFileId = sealedFileId;
        DocumentHashPost = hashPost;
        SealedAtUtc = nowUtc;
        SealLevel = sealLevel;
        AppliedFooterMode = appliedFooterMode;
        FooterSkippedPages = footerSkippedPages;
        return Result.Success();
    }

    internal Result RecordCertificate(Guid certificateFileId)
    {
        if (certificateFileId == Guid.Empty)
            return Result.Failure(new Error("Signature.Document.CertificateFile", "CertificateFileId is required."));

        if (SealedFileId is null || DocumentHashPost is null || SealedAtUtc is null)
            return Result.Failure(
                new Error("Signature.Document.NotSealed", "A document certificate requires a sealed document.")
            );

        CertificateFileId = certificateFileId;
        return Result.Success();
    }

    // El sellado nunca llegó a CloudStorage: el documento vuelve a "por sellar". Su certificado atestigua
    // el hash de ese sellado, así que también cae (RecordCertificate exige documento sellado).
    internal void ReleaseSeal()
    {
        SealedFileId = null;
        DocumentHashPost = null;
        SealedAtUtc = null;
        SealLevel = null;
        AppliedFooterMode = null;
        FooterSkippedPages = null;
        CertificateFileId = null;
    }

    internal void ReleaseCertificate() => CertificateFileId = null;

    internal Result ReplaceOriginalFile(Guid newFileId, int? newPageCount)
    {
        if (newFileId == Guid.Empty)
            return Result.Failure(new Error("Signature.Document.OriginalFile", "OriginalFileId is required."));
        if (newPageCount is <= 0)
            return Result.Failure(
                new Error("Signature.Document.PageCount", "PageCount must be greater than zero when provided.")
            );

        OriginalFileId = newFileId;
        PageCount = newPageCount;
        DocumentHashPre = null;
        // La pista era del archivo anterior; el modo elegido se conserva.
        FormHint = null;
        VerificationStatus = DocumentVerificationStatus.Pending;
        RejectionCode = null;
        RejectionReason = null;
        SealedFileId = null;
        CertificateFileId = null;
        DocumentHashPost = null;
        SealedAtUtc = null;
        SealLevel = null;
        AppliedFooterMode = null;
        FooterSkippedPages = null;
        return Result.Success();
    }

    internal void SetFooterMode(FooterMode? footerMode) => FooterMode = footerMode;

    internal Result Rename(string newTitle)
    {
        var result = NormalizeTitle(newTitle);
        if (result.IsFailure)
            return Result.Failure(result.Error);

        Title = result.Value;
        return Result.Success();
    }

    internal Result Reorder(int newOrder)
    {
        if (newOrder < 1)
            return Result.Failure(
                new Error("Signature.Document.Order", "Document order must be greater than or equal to 1.")
            );

        Order = newOrder;
        return Result.Success();
    }

    private static Result<string> NormalizeTitle(string title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return Result.Failure<string>(new Error("Signature.Document.Title", "Document title is required."));

        var normalized = title.Trim();
        return normalized.Length <= MaxTitleLength
            ? Result.Success(normalized)
            : Result.Failure<string>(
                new Error("Signature.Document.Title", $"Document title cannot exceed {MaxTitleLength} characters.")
            );
    }
}
