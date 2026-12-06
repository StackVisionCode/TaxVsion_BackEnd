using BuildingBlocks.Common;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using TaxVision.FinancialInsights.Application.Imports.Abstractions;
using TaxVision.FinancialInsights.Application.Platform;
using Wolverine;

namespace TaxVision.FinancialInsights.Application.Imports.Commands;

/// <summary>Resultado del backfill: lotes revisados y archivos declarados (o por declarar en <c>DryRun</c>).</summary>
public sealed record RedeclaredFileSourcesReport(bool DryRun, int BatchesScanned, int FilesDeclared);

/// <summary>
/// Backfill: vuelve a declarar en CloudStorage el archivo de cada documento de los lotes del tenant como estado de
/// cuenta del lote. No modifica filas de FinancialInsights. Idempotente. <paramref name="DryRun"/> solo cuenta.
/// </summary>
public sealed record RedeclareFileSourcesCommand(
    Guid TenantId,
    bool DryRun,
    string Reason,
    PlatformOperatorStamp? Operator = null
);

public static class RedeclareFileSourcesHandler
{
    private const int PageSize = 500;
    public const int MinReasonLength = 10;
    public const int MaxReasonLength = 500;

    // El registro va en el outbox del handler; las páginas ya salieron en sus propias unidades.
    public static async Task<Result<RedeclaredFileSourcesReport>> Handle(
        RedeclareFileSourcesCommand command,
        IImportBatchRepository batches,
        IFileSourceDeclarationPublisher publisher,
        ICorrelationContext correlation,
        IMessageBus bus,
        ILogger<RedeclareFileSourcesCommand> logger,
        CancellationToken ct
    )
    {
        var result = await RunAsync(command, batches, publisher, correlation, logger, ct);
        if (result.IsSuccess)
            await FinancialInsightsOperatorAudit.RecordRepairAsync(
                bus,
                command.Operator,
                FinancialInsightsOperatorAudit.FileSourcesRedeclared,
                FinancialInsightsOperatorAudit.RepairResource,
                command.TenantId.ToString(),
                command.TenantId,
                command.Reason,
                new
                {
                    result.Value.DryRun,
                    result.Value.BatchesScanned,
                    result.Value.FilesDeclared,
                },
                logger
            );
        return result;
    }

    private static async Task<Result<RedeclaredFileSourcesReport>> RunAsync(
        RedeclareFileSourcesCommand command,
        IImportBatchRepository batches,
        IFileSourceDeclarationPublisher publisher,
        ICorrelationContext correlation,
        ILogger<RedeclareFileSourcesCommand> logger,
        CancellationToken ct
    )
    {
        // Se valida antes de tocar datos.
        if (command.TenantId == Guid.Empty)
            return Result.Failure<RedeclaredFileSourcesReport>(new Error("Validation.Failed", "tenantId is required."));
        var reason = command.Reason?.Trim() ?? "";
        if (reason.Length is < MinReasonLength or > MaxReasonLength)
            return Result.Failure<RedeclaredFileSourcesReport>(
                new Error(
                    "Validation.Failed",
                    $"A reason of {MinReasonLength} to {MaxReasonLength} characters is required."
                )
            );

        logger.LogInformation(
            "Redeclaring financial file sources for tenant {TenantId} (dryRun {DryRun}). Reason: {Reason}",
            command.TenantId,
            command.DryRun,
            reason
        );
        var files = await batches.ListFilesAsync(command.TenantId, ct);
        var declarations = files
            .Select(file =>
                ImportFileSources.Declaration(
                    command.TenantId,
                    file.BatchId,
                    file.CustomerId,
                    file.FileId,
                    correlation.CorrelationId
                )
            )
            .ToList();

        if (!command.DryRun)
            foreach (var page in declarations.Chunk(PageSize))
            {
                var published = await publisher.PublishAsync(page, ct);
                if (published.IsFailure)
                    return Result.Failure<RedeclaredFileSourcesReport>(published.Error);
            }

        var batchesScanned = files.Select(file => file.BatchId).Distinct().Count();
        return Result.Success(new RedeclaredFileSourcesReport(command.DryRun, batchesScanned, declarations.Count));
    }
}
