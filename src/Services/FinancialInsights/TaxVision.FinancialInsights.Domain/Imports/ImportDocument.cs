using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.FinancialInsights.Domain.Imports;

/// <summary>Documento de un lote. Solo cambia de estado a través de <see cref="ImportBatch"/>.</summary>
public sealed class ImportDocument : ITenantOwned
{
    public const int MaxFailureReasonLength = 128;
    public const int MaxReviewReasonLength = 64;
    public const int ContentHashLength = 64;

    /// <summary>Motivo de rechazo: el cliente ya tiene importado un archivo con el mismo contenido.</summary>
    public const string DuplicateFileReason = "DuplicateFile";

    /// <summary>Motivo de revisión: otro estado de la misma cuenta cubre parte del mismo periodo.</summary>
    public const string OverlappingPeriodReason = "OverlappingPeriod";

    // Retenciones que pasan solas (cupo del mes, respuesta cortada, acceso retirado). El resto depende del propio
    // documento y se repetiría igual.
    private static readonly HashSet<string> PassingHoldReasons = ["TenantAiLimit", "OpenAiIncomplete", "AccessChanged"];

    private ImportDocument() { }

    public Guid Id { get; private set; }
    public Guid BatchId { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid FileId { get; private set; }
    public ImportDocumentStatus Status { get; private set; }
    public string? FailureReason { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    // Lo que el estado dice de sí mismo. Vacío en los documentos analizados antes de guardarlo.
    public string? InstitutionName { get; private set; }
    public string? AccountLast4 { get; private set; }
    public string? AccountType { get; private set; }
    public DateOnly? StatementStart { get; private set; }
    public DateOnly? StatementEnd { get; private set; }

    // SHA-256 del archivo en minúsculas. Vacío en los documentos registrados antes de guardarlo.
    public string? ContentHash { get; private set; }

    // Por qué un documento ya analizado pide revisión. No es un fallo: sus movimientos están guardados.
    public string? ReviewReason { get; private set; }

    // Huecos de la lectura: páginas cuyo tramo no se completó y sugerencias que no se pudieron guardar.
    public int UnreadPages { get; private set; }
    public int DiscardedSuggestions { get; private set; }

    /// <summary>
    /// Fallido, o retenido sin analizar por una causa pasajera. Falta comprobar que nunca se llamó al modelo.
    /// </summary>
    public bool CanRetry => IsRetryable(Status, FailureReason);

    public static bool IsRetryable(ImportDocumentStatus status, string? failureReason) =>
        status == ImportDocumentStatus.Failed
        || (
            status == ImportDocumentStatus.NeedsReview
            && failureReason is not null
            && PassingHoldReasons.Contains(failureReason)
        );

    /// <summary>
    /// El documento tiene o puede llegar a tener movimientos. Uno rechazado, fallido o retenido sin analizar no los
    /// tiene, y su contenido se puede volver a enviar.
    /// </summary>
    public bool HoldsContent =>
        Status is not (ImportDocumentStatus.Rejected or ImportDocumentStatus.Failed)
        && !(Status == ImportDocumentStatus.NeedsReview && FailureReason is not null);

    /// <summary>El hash en minúsculas, o nada si no es un SHA-256 en hexadecimal.</summary>
    public static string? NormalizeHash(string? value)
    {
        var hash = value?.Trim().ToLowerInvariant();
        return hash is { Length: ContentHashLength } && hash.All(char.IsAsciiHexDigit) ? hash : null;
    }

    // Un intento de moverlo de tenant se ignora; la raíz devuelve el error.
    void ITenantOwned.SetTenant(Guid tenantId)
    {
        if (TenantGuard.CanAssign(TenantId, tenantId).IsSuccess)
            TenantId = tenantId;
    }

    internal static ImportDocument Create(Guid batchId, Guid tenantId, Guid fileId) =>
        new()
        {
            Id = Guid.NewGuid(),
            BatchId = batchId,
            TenantId = tenantId,
            FileId = fileId,
            Status = ImportDocumentStatus.AwaitingScan,
            UpdatedAtUtc = DateTime.UtcNow,
        };

    internal Result MarkReady(string? contentHash = null)
    {
        var moved = Move(ImportDocumentStatus.AwaitingScan, ImportDocumentStatus.Ready, null);
        if (moved.IsSuccess)
            ContentHash = NormalizeHash(contentHash) ?? ContentHash;
        return moved;
    }

    internal Result Reject(string reason) =>
        MoveWithReason(ImportDocumentStatus.AwaitingScan, ImportDocumentStatus.Rejected, reason);

    internal Result StartProcessing() => Move(ImportDocumentStatus.Ready, ImportDocumentStatus.Processing, null);

    internal Result ReturnToQueue() => Move(ImportDocumentStatus.Processing, ImportDocumentStatus.Ready, null);

    internal Result Complete(
        bool needsReview,
        StatementDetails? statement,
        string? reviewReason = null,
        DocumentReadGaps? gaps = null
    )
    {
        var reason = string.IsNullOrWhiteSpace(reviewReason) ? null : reviewReason.Trim();
        var incomplete = gaps is { Any: true };
        var moved = Move(
            ImportDocumentStatus.Processing,
            needsReview || incomplete || reason is not null
                ? ImportDocumentStatus.NeedsReview
                : ImportDocumentStatus.Completed,
            null
        );
        if (moved.IsFailure)
            return moved;
        ReviewReason = reason is { Length: > MaxReviewReasonLength } ? reason[..MaxReviewReasonLength] : reason;
        UnreadPages = gaps?.UnreadPages ?? 0;
        DiscardedSuggestions = gaps?.DiscardedSuggestions ?? 0;
        if (statement is null)
            return moved;
        InstitutionName = statement.InstitutionName;
        AccountLast4 = statement.AccountLast4;
        AccountType = statement.AccountType;
        StatementStart = statement.StatementStart;
        StatementEnd = statement.StatementEnd;
        return moved;
    }

    internal Result Fail(string reason) =>
        MoveWithReason(ImportDocumentStatus.Processing, ImportDocumentStatus.Failed, reason);

    internal Result HoldForReview(string reason) =>
        MoveWithReason(ImportDocumentStatus.Processing, ImportDocumentStatus.NeedsReview, reason);

    internal Result RetryBeforeInference(bool inferenceAttempted)
    {
        if (!CanRetry)
            return Result.Failure(FinancialInsightsErrors.NotRetryable);
        // Reintentar después de llamar al modelo se volvería a cobrar.
        if (inferenceAttempted)
            return Result.Failure(FinancialInsightsErrors.InferenceAlreadyAttempted);
        return Move(Status, ImportDocumentStatus.Ready, null);
    }

    private Result MoveWithReason(ImportDocumentStatus from, ImportDocumentStatus to, string reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure(FinancialInsightsErrors.FailureReasonRequired);
        var trimmed = reason.Trim();
        return Move(from, to, trimmed.Length > MaxFailureReasonLength ? trimmed[..MaxFailureReasonLength] : trimmed);
    }

    private Result Move(ImportDocumentStatus from, ImportDocumentStatus to, string? reason)
    {
        if (Status != from)
            return Result.Failure(FinancialInsightsErrors.InvalidTransition);
        Status = to;
        FailureReason = reason;
        UpdatedAtUtc = DateTime.UtcNow;
        return Result.Success();
    }
}
