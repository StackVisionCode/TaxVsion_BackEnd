using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Signature.Application.Abstractions;
using TaxVision.Signature.Application.Documents;
using TaxVision.Signature.Domain.Requests;
using TaxVision.Signature.Domain.Validation;

namespace TaxVision.Signature.Application.Documents.Commands.Validate;

/// <summary>
/// Preflight de documento antes de subirlo como <c>OriginalFileId</c> de una
/// <c>SignatureRequest</c>. Fases explícitas por método privado:
/// <list type="number">
///   <item>Delegar en <see cref="IPdfInspector"/> el análisis técnico y aplicar los límites del tenant.</item>
///   <item>Convertir el veredicto en <see cref="DocumentValidationRecord"/> (Accepted/Rejected).</item>
///   <item>Persistir el registro y mapear a la respuesta.</item>
/// </list>
/// </summary>
public static class ValidateDocumentHandler
{
    public static async Task<Result<ValidateDocumentResponse>> Handle(
        ValidateDocumentCommand cmd,
        IPdfInspector inspector,
        IDocumentLimitsResolver limitsResolver,
        IDocumentValidationRepository repository,
        IUnitOfWork unitOfWork,
        CancellationToken ct
    )
    {
        var basicChecks = ValidateInputs(cmd);
        if (basicChecks.IsFailure)
            return Result.Failure<ValidateDocumentResponse>(basicChecks.Error);

        var limits = await limitsResolver.ResolveAsync(cmd.TenantId, ct);
        var inspection = inspector.Inspect(cmd.Content, cmd.ContentType);
        var outcome = DocumentAcceptancePolicy.Combine(inspection, limits);
        var recordResult = BuildRecord(cmd, outcome);
        if (recordResult.IsFailure)
            return Result.Failure<ValidateDocumentResponse>(recordResult.Error);

        // La pista del título queda en el registro: la verificación del documento la reutiliza.
        var titleHint = OfficialFormCatalog.FromText(inspection.Title);
        recordResult.Value.RecordTitleFormHint(titleHint);
        await repository.AddAsync(recordResult.Value, ct);
        await unitOfWork.SaveChangesAsync(ct);
        var formHint = titleHint ?? OfficialFormCatalog.FromText(cmd.FileName);
        return Result.Success(MapToResponse(outcome, recordResult.Value.Id, formHint));
    }

    private static Result ValidateInputs(ValidateDocumentCommand cmd)
    {
        if (cmd.Content is null || cmd.Content.Length == 0)
            return Result.Failure(new Error("Signature.DocumentValidation.Empty", "Document content is required."));
        if (string.IsNullOrWhiteSpace(cmd.FileName))
            return Result.Failure(new Error("Signature.DocumentValidation.FileName", "FileName is required."));
        if (string.IsNullOrWhiteSpace(cmd.ContentType))
            return Result.Failure(new Error("Signature.DocumentValidation.ContentType", "ContentType is required."));
        return Result.Success();
    }

    private static Result<DocumentValidationRecord> BuildRecord(
        ValidateDocumentCommand cmd,
        DocumentValidationOutcome outcome
    )
    {
        if (outcome.IsAcceptable)
        {
            return DocumentValidationRecord.RecordAccepted(
                cmd.TenantId,
                cmd.RequestedByUserId,
                outcome.ContentSha256,
                cmd.FileName,
                cmd.ContentType,
                outcome.SizeBytes,
                outcome.PageCount ?? 0,
                outcome.HasExistingSignatures
            );
        }

        var first =
            outcome.Issues.Count > 0
                ? outcome.Issues[0]
                : new DocumentValidationIssue("Signature.DocumentValidation.Unknown", "Document rejected.");
        return DocumentValidationRecord.RecordRejected(
            cmd.TenantId,
            cmd.RequestedByUserId,
            outcome.ContentSha256,
            cmd.FileName,
            cmd.ContentType,
            outcome.SizeBytes,
            outcome.PageCount,
            outcome.HasExistingSignatures,
            first.Code,
            first.Message
        );
    }

    private static ValidateDocumentResponse MapToResponse(
        DocumentValidationOutcome outcome,
        Guid recordId,
        OfficialFormHint? formHint
    ) =>
        new(
            outcome.IsAcceptable,
            outcome.Issues.Select(i => new DocumentValidationIssueResponse(i.Code, i.Message)).ToList(),
            outcome.ContentSha256,
            outcome.SizeBytes,
            outcome.PageCount,
            outcome.HasExistingSignatures,
            recordId,
            formHint is { } hint ? [hint.ToString()] : []
        );
}
