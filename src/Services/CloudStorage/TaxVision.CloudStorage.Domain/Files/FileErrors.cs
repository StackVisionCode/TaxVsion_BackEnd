using BuildingBlocks.Results;

namespace TaxVision.CloudStorage.Domain.Files;

public static class FileErrors
{
    public static readonly Error InvalidObjectKey = new(
        "File.InvalidObjectKey",
        "The generated object key is invalid."
    );
    public static readonly Error InvalidChecksum = new("File.InvalidChecksum", "The SHA-256 checksum is invalid.");
    public static readonly Error InvalidSize = new("File.InvalidSize", "File size must be greater than zero.");
    public static readonly Error YearRequired = new(
        "File.YearRequired",
        "A tax year is required for this folder type."
    );
    public static readonly Error OwnerRequired = new(
        "File.OwnerRequired",
        "An owner identifier is required for this owner type."
    );

    // F1-10 (PC-06): un archivo reportado queda retenido; aprobarlo lo liberaría.
    public static readonly Error ReportedFileCannotBeApproved = new(
        "ContentModeration.ReportedFileCannotBeApproved",
        "This file was reported and is on legal hold. It can't be approved."
    );

    public static readonly Error InvalidTransition = new(
        "File.InvalidTransition",
        "The requested file status transition is invalid."
    );
    public static readonly Error NotFound = new("File.NotFound", "The file was not found.");
    public static readonly Error Forbidden = new(
        "File.Forbidden",
        "The actor cannot access files owned by another customer."
    );
    public static readonly Error NotAvailable = new("File.NotAvailable", "The file has not passed the security scan.");
    public static readonly Error UploadSizeMismatch = new(
        "File.UploadSizeMismatch",
        "The uploaded object size does not match the declared size."
    );
    public static readonly Error UnsupportedType = new(
        "File.UnsupportedType",
        "The file type is not allowed or does not match its content."
    );
    public static readonly Error ExclusiveToClientForms = new(
        "File.ExclusiveToClientForms",
        "Client Forms files cannot be moved or reassigned. Copy the file instead."
    );
    public static readonly Error ClientFormsDestinationNotAllowed = new(
        "File.ClientFormsDestinationNotAllowed",
        "Files cannot be copied into Client Forms. That folder only receives form uploads."
    );

    // Avatars solo recibe archivos guardados por un servicio (Auth/Customer normalizan la imagen).
    public static readonly Error FolderReserved = new(
        "File.FolderReserved",
        "This folder only accepts files saved by TaxVision services."
    );
    public static readonly Error OwnerMismatch = new(
        "File.OwnerMismatch",
        "The file owner does not match the expected owner."
    );
    public static readonly Error InvalidReassignmentRequest = new(
        "File.InvalidReassignmentRequest",
        "The reassignment request is invalid."
    );
    public static readonly Error InvalidSourceDeclaration = new(
        "File.InvalidSourceDeclaration",
        "The file source declaration is invalid."
    );

    /// <summary>
    /// Antes esto caia en UnsupportedType junto con extension/content-type invalidos —
    /// un archivo rechazado solo por tamano (ej. una grabacion de meeting sobre el
    /// MaxFileSizeBytes de la oficina) mostraba el mismo mensaje enganoso "tipo de
    /// archivo no permitido", llevando a debuggear la whitelist de tipos en vez del
    /// limite real de tamano del plan.
    /// </summary>
    public static readonly Error FileTooLarge = new(
        "File.TooLarge",
        "The file exceeds the maximum size allowed for this plan and folder."
    );
    public static readonly Error LegalHold = new("File.LegalHold", "The file is under legal hold.");
    public static readonly Error AlreadyLegalHeld = new(
        "File.AlreadyLegalHeld",
        "The file is already under legal hold."
    );
    public static readonly Error NotLegalHeld = new("File.NotLegalHeld", "The file is not under legal hold.");

    // PB-11: el PDF firmado y el acta siguen el plazo y el legal hold de su solicitud de firma.
    public static readonly Error SignatureRetention = new(
        "File.SignatureRetention",
        "Signed documents and their certificates are kept until the signature request's retention period ends."
    );
    public static readonly Error SignatureLegalHold = new(
        "File.SignatureLegalHold",
        "This signed document can't be deleted while its signature request is on legal hold."
    );
    public static readonly Error LegalHoldNotYours = new(
        "File.LegalHoldNotYours",
        "This legal hold was placed by someone else and only they can lift it."
    );

    /// <summary>Fase B2 — ZIP download excede el cap duro de cantidad de archivos.</summary>
    public static readonly Error TooManyItems = new("File.TooManyItems", "Too many files requested for a single ZIP.");

    /// <summary>Fase B2 — ZIP download excede el cap duro de tamano agregado.</summary>
    public static readonly Error ZipTooLarge = new(
        "File.ZipTooLarge",
        "The combined size of the requested files exceeds the ZIP download limit."
    );

    /// <summary>Fase B2 — el body no trajo ningun fileId ni folderId.</summary>
    public static readonly Error NoFilesRequested = new(
        "File.NoFilesRequested",
        "At least one file or folder must be requested."
    );

    /// <summary>Fase B2.1 — fileIds+folderIds validos pero sin ningun archivo Available para incluir (carpetas vacias o aun escaneando).</summary>
    public static readonly Error NoFilesResolved = new(
        "File.NoFilesResolved",
        "The requested files and folders did not resolve to any downloadable file."
    );

    /// <summary>Fase B2.1 — cap duro de cantidad de carpetas por descarga ZIP (413 si se supera), chequeado antes de resolver su contenido.</summary>
    public static readonly Error TooManyFolders = new(
        "File.TooManyFolders",
        "Too many folders requested for a single ZIP."
    );

    /// <summary>El objeto no está en temp ni en main: irrecuperable, hay que volver a subirlo.</summary>
    public static readonly Error BlobMissing = new(
        "Storage.BlobMissing",
        "The stored object for this file no longer exists. Upload the file again."
    );

    public static readonly Error ScanAttemptsExhausted = new(
        "File.ScanAttemptsExhausted",
        "The file scan was requeued too many times without finishing."
    );

    public static readonly Error ScanNotStuck = new(
        "File.ScanNotStuck",
        "The file scan is still within its normal processing time."
    );

    /// <summary>Fase U — el ensamblado final del multipart upload en el storage fallo (ETags invalidos, parte faltante, etc).</summary>
    public static readonly Error MultipartCompleteFailed = new(
        "File.MultipartCompleteFailed",
        "The multipart upload could not be completed."
    );
}
