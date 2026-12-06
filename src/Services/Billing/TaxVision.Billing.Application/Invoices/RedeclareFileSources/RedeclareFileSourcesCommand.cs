using BuildingBlocks.Common;
using BuildingBlocks.Messaging;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using TaxVision.Billing.Application.Abstractions;
using TaxVision.Billing.Application.Invoices.IntegrationEvents;
using TaxVision.Billing.Application.Platform;
using Wolverine;

namespace TaxVision.Billing.Application.Invoices.RedeclareFileSources;

/// <summary>Resultado del backfill: facturas miradas y archivos declarados (o por declarar, con DryRun).</summary>
public sealed record RedeclaredFileSourcesReport(bool DryRun, int ResourcesScanned, int FilesDeclared);

/// <summary>
/// Backfill (una vez por oficina): re-declara en CloudStorage el PdfFileId y el PaidPdfFileId de cada factura
/// como <c>invoice_pdf</c>. Con <paramref name="DryRun"/> solo cuenta. Idempotente: repetirlo no cambia nada.
/// </summary>
public sealed record RedeclareFileSourcesCommand(
    Guid TenantId,
    bool DryRun,
    string Reason,
    PlatformOperatorStamp? Operator = null
);

public static class RedeclareFileSourcesHandler
{
    public const int PageSize = 500;
    public const int MinReasonLength = 10;
    public const int MaxReasonLength = 500;

    // Al terminar (también en simulación) el registro de auditoría sale en el outbox del handler, solo con conteos.
    public static async Task<Result<RedeclaredFileSourcesReport>> Handle(
        RedeclareFileSourcesCommand command,
        IInvoicePdfFileReader reader,
        IIntegrationEventPagePublisher publisher,
        ICorrelationContext correlation,
        TimeProvider clock,
        IMessageBus bus,
        ILogger<RedeclareFileSourcesCommand> logger,
        CancellationToken ct
    )
    {
        var result = await RepairAsync(command, reader, publisher, correlation, clock, logger, ct);
        if (result.IsSuccess)
            await BillingOperatorAudit.RecordRepairAsync(
                bus,
                command.Operator,
                BillingOperatorAudit.FileSourcesRedeclared,
                BillingOperatorAudit.RepairResource,
                command.TenantId.ToString(),
                command.TenantId,
                command.Reason,
                new
                {
                    result.Value.DryRun,
                    result.Value.ResourcesScanned,
                    result.Value.FilesDeclared,
                },
                logger
            );
        return result;
    }

    private static Task<Result<RedeclaredFileSourcesReport>> RepairAsync(
        RedeclareFileSourcesCommand command,
        IInvoicePdfFileReader reader,
        IIntegrationEventPagePublisher publisher,
        ICorrelationContext correlation,
        TimeProvider clock,
        ILogger<RedeclareFileSourcesCommand> logger,
        CancellationToken ct
    )
    {
        // Se valida antes de tocar datos.
        if (command.TenantId == Guid.Empty)
            return Task.FromResult(
                Result.Failure<RedeclaredFileSourcesReport>(new Error("Validation.Failed", "tenantId is required."))
            );
        var reason = command.Reason?.Trim() ?? "";
        if (reason.Length is < MinReasonLength or > MaxReasonLength)
            return Task.FromResult(
                Result.Failure<RedeclaredFileSourcesReport>(
                    new Error(
                        "Validation.Failed",
                        $"A reason of {MinReasonLength} to {MaxReasonLength} characters is required."
                    )
                )
            );

        logger.LogInformation(
            "Redeclaring invoice file sources for tenant {TenantId} (dryRun {DryRun}). Reason: {Reason}",
            command.TenantId,
            command.DryRun,
            reason
        );
        return RunAsync(command, reader, publisher, correlation, clock, PageSize, ct);
    }

    /// <summary>Una página por transacción con outbox; no modifica filas de Billing.</summary>
    public static async Task<Result<RedeclaredFileSourcesReport>> RunAsync(
        RedeclareFileSourcesCommand command,
        IInvoicePdfFileReader reader,
        IIntegrationEventPagePublisher publisher,
        ICorrelationContext correlation,
        TimeProvider clock,
        int pageSize,
        CancellationToken ct
    )
    {
        int scanned = 0,
            declared = 0;
        while (true)
        {
            var page = await reader.ListPageAsync(command.TenantId, scanned, pageSize, ct);
            if (page.Count == 0)
                break;

            var events = Declarations(command.TenantId, page, clock, correlation.CorrelationId);
            if (!command.DryRun && events.Count > 0)
                await publisher.PublishPageAsync(events, ct);

            scanned += page.Count;
            declared += events.Count;
            if (page.Count < pageSize)
                break;
        }

        return Result.Success(new RedeclaredFileSourcesReport(command.DryRun, scanned, declared));
    }

    private static List<IIntegrationEvent> Declarations(
        Guid tenantId,
        IReadOnlyList<InvoicePdfFileRow> page,
        TimeProvider clock,
        string correlationId
    )
    {
        var nowUtc = clock.GetUtcNow().UtcDateTime;
        return page.SelectMany(row => InvoicePdfSource.DeclareCurrent(tenantId, row, nowUtc, correlationId))
            .Cast<IIntegrationEvent>()
            .ToList();
    }
}
