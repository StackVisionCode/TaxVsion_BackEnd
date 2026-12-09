using System.Globalization;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.FinancialInsights.Application.Imports.Abstractions;
using TaxVision.FinancialInsights.Domain.Imports;

namespace TaxVision.FinancialInsights.Application.Imports.Processing;

/// <summary>Movimiento tal como lo devolvió el modelo; se valida en el dominio antes de guardarse.</summary>
public sealed record SuggestedMovementInput(
    string TransactionDate,
    string Description,
    decimal Amount,
    string Currency,
    string Direction,
    string SuggestedCategory,
    int SourcePage
);

/// <summary>Banco, cuenta y periodo tal como los devolvió el modelo; el dominio decide qué se conserva.</summary>
public sealed record StatementInput(
    string? InstitutionName,
    string? AccountLast4,
    string? AccountType,
    string? PeriodStart,
    string? PeriodEnd
);

/// <summary>
/// Resultado del worker para un documento tomado. Una unidad por transacción: movimientos, uso del cupo y el estado
/// del lote se guardan juntos, y el aviso de cierre sale por el outbox en la misma transacción.
/// </summary>
public sealed record CompleteImportDocumentCommand(
    Guid TenantId,
    Guid DocumentId,
    IReadOnlyList<SuggestedMovementInput> Movements,
    bool NeedsReview,
    int PageCount,
    int InputTokens,
    int OutputTokens,
    StatementInput? Statement = null,
    int UnreadPages = 0
);

public static class CompleteImportDocumentHandler
{
    public static async Task<Result<ImportDocumentStatus>> Handle(
        CompleteImportDocumentCommand command,
        IImportBatchRepository batches,
        IFinancialMovementRepository movements,
        IAiReservationRepository reservations,
        IUnitOfWork unitOfWork,
        CancellationToken ct
    )
    {
        var batch = await batches.GetByDocumentAsync(command.TenantId, command.DocumentId, ct);
        var document = batch?.FindDocument(command.DocumentId);
        if (batch is null || document is null)
            return Result.Failure<ImportDocumentStatus>(FinancialInsightsErrors.DocumentNotFound);

        // Una sugerencia inválida no se guarda: el documento queda para revisión.
        var needsReview = command.NeedsReview || command.Movements.Count == 0;
        var accepted = new List<FinancialMovement>();
        var discarded = 0;
        foreach (var suggestion in command.Movements)
        {
            if (
                !DateOnly.TryParseExact(
                    suggestion.TransactionDate,
                    "yyyy-MM-dd",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out var date
                )
                || suggestion.SourcePage > command.PageCount
            )
            {
                needsReview = true;
                discarded++;
                continue;
            }
            var movement = FinancialMovement.Create(
                command.TenantId,
                batch.CustomerId,
                document.Id,
                date,
                suggestion.Description,
                suggestion.Amount,
                suggestion.Currency,
                suggestion.Direction,
                suggestion.SuggestedCategory,
                suggestion.SourcePage
            );
            if (movement.IsSuccess)
            {
                accepted.Add(movement.Value);
                continue;
            }
            needsReview = true;
            discarded++;
        }

        var statement = command.Statement is { } read
            ? StatementDetails.Create(
                read.InstitutionName,
                read.AccountLast4,
                read.AccountType,
                Day(read.PeriodStart),
                Day(read.PeriodEnd)
            )
            : null;
        // Dos estados de la misma cuenta que se pisan pueden traer los mismos movimientos: se guardan y se avisa.
        var overlaps =
            statement is { AccountLast4: { } account, StatementStart: { } start, StatementEnd: { } end }
            && await batches.AnyOverlappingStatementAsync(
                command.TenantId,
                batch.CustomerId,
                document.Id,
                account,
                start,
                end,
                ct
            );
        var completed = batch.CompleteDocument(
            document.Id,
            needsReview,
            statement,
            overlaps ? ImportDocument.OverlappingPeriodReason : null,
            // El documento guarda cuánto quedó sin leer: lo descartado ya no pasa sin dejar rastro.
            new DocumentReadGaps(command.UnreadPages, discarded)
        );
        if (completed.IsFailure)
            return Result.Failure<ImportDocumentStatus>(completed.Error);

        foreach (var movement in accepted)
            movements.Add(movement);
        var reservation = await reservations.GetForDocumentAsync(command.TenantId, document.Id, ct);
        reservation?.RecordUsage(command.InputTokens, command.OutputTokens);
        await unitOfWork.SaveChangesAsync(ct);
        return Result.Success(document.Status);
    }

    // Una fecha que no viene en formato ISO no se adivina.
    private static DateOnly? Day(string? value) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : null;
}

public enum ImportDocumentStop
{
    ReturnToQueue,
    HoldForReview,
    Fail,
}

/// <summary>El worker detiene un documento tomado: lo devuelve a la cola, lo deja para revisión o lo marca fallido.</summary>
/// <param name="ReleaseReservation">
/// Devuelve el cupo si el documento lo tomó y no llegó a usarlo (un reinicio en plena llamada al modelo).
/// </param>
public sealed record StopImportDocumentCommand(
    Guid TenantId,
    Guid DocumentId,
    ImportDocumentStop Stop,
    string Reason,
    bool ReleaseReservation = false
);

public static class StopImportDocumentHandler
{
    public static async Task<Result<ImportDocumentStatus>> Handle(
        StopImportDocumentCommand command,
        IImportBatchRepository batches,
        IAiReservationRepository reservations,
        IUnitOfWork unitOfWork,
        CancellationToken ct
    )
    {
        var batch = await batches.GetByDocumentAsync(command.TenantId, command.DocumentId, ct);
        var document = batch?.FindDocument(command.DocumentId);
        if (batch is null || document is null)
            return Result.Failure<ImportDocumentStatus>(FinancialInsightsErrors.DocumentNotFound);

        var stopped = command.Stop switch
        {
            ImportDocumentStop.ReturnToQueue => batch.ReturnDocumentToQueue(document.Id),
            ImportDocumentStop.HoldForReview => batch.HoldDocumentForReview(document.Id, command.Reason),
            _ => batch.FailDocument(document.Id, command.Reason),
        };
        if (stopped.IsFailure)
            return Result.Failure<ImportDocumentStatus>(stopped.Error);

        // Un cupo con uso registrado ya se cobró y se queda; el que no se usó vuelve con el mismo guardado.
        if (
            command.ReleaseReservation
            && await reservations.GetForDocumentAsync(command.TenantId, document.Id, ct)
                is { CompletedAtUtc: null } unused
        )
            reservations.Remove(unused);

        await unitOfWork.SaveChangesAsync(ct);
        return Result.Success(document.Status);
    }
}

/// <summary>
/// Lo que CloudStorage dice de un archivo que sigue esperando el escaneo, cuando el aviso del escaneo no llegó.
/// </summary>
/// <param name="TimedOut">El documento ya esperó más del tope: si sigue sin escanearse, se rechaza.</param>
public sealed record SettlePendingScanCommand(
    Guid TenantId,
    Guid FileId,
    ImportFileState State,
    string? ContentHash,
    bool TimedOut
);

public static class SettlePendingScanHandler
{
    public const string ScanTimeoutReason = "ScanTimeout";

    public static async Task<Result<ImportDocumentStatus>> Handle(
        SettlePendingScanCommand command,
        IImportBatchRepository batches,
        IUnitOfWork unitOfWork,
        CancellationToken ct
    )
    {
        var batch = await batches.GetByFileAsync(command.TenantId, command.FileId, ct);
        var document = batch?.Documents.FirstOrDefault(d => d.FileId == command.FileId);
        if (batch is null || document is null)
            return Result.Failure<ImportDocumentStatus>(FinancialInsightsErrors.DocumentNotFound);

        Result? settled = command.State switch
        {
            ImportFileState.Ready => await ImportAccessRules.AcceptScannedFileAsync(
                batch,
                command.FileId,
                command.ContentHash,
                batches,
                ct
            ),
            ImportFileState.Ineligible => batch.RejectFile(command.FileId, "FileNotEligible"),
            ImportFileState.AwaitingScan when command.TimedOut => batch.RejectFile(command.FileId, ScanTimeoutReason),
            // Sigue escaneándose o CloudStorage no contestó: se pregunta otra vez más tarde.
            _ => null,
        };
        if (settled is null)
            return Result.Success(document.Status);
        if (settled.IsFailure)
            return Result.Failure<ImportDocumentStatus>(settled.Error);

        await unitOfWork.SaveChangesAsync(ct);
        return Result.Success(document.Status);
    }
}
