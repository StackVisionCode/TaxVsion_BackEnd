using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using TaxVision.Correspondence.Application.Abstractions;
using TaxVision.Correspondence.Application.Platform;
using Wolverine;
using Wolverine.Attributes;

namespace TaxVision.Correspondence.Application.Ingest;

/// <summary>
/// Ver <see cref="RepairCrossCustomerThreadsCommand"/>. Sin transacción propia: cada hilo es una unidad aparte
/// (<see cref="RepairCrossCustomerThreadCommand"/>), así un hilo que falla no revierte los ya reparados.
/// </summary>
public static class RepairCrossCustomerThreadsHandler
{
    public const int MinReasonLength = 10;
    public const int MaxReasonLength = 500;

    // Sin transacción del handler: el registro sale al final, solo con los conteos (nunca ids de hilos).
    [NonTransactional]
    public static async Task<Result<RepairCrossCustomerThreadsReport>> Handle(
        RepairCrossCustomerThreadsCommand command,
        IIncomingEmailRepository incomingEmails,
        IMessageBus bus,
        ILogger<RepairCrossCustomerThreadsCommand> logger,
        CancellationToken ct
    )
    {
        var result = await RunAsync(command, incomingEmails, bus, logger, ct);
        if (result.IsSuccess)
            await CorrespondenceOperatorAudit.RecordRepairAsync(
                bus,
                command.Operator,
                CorrespondenceOperatorAudit.CrossCustomerThreadsRepaired,
                CorrespondenceOperatorAudit.RepairResource,
                command.TenantId.ToString(),
                command.TenantId,
                command.Reason,
                new
                {
                    result.Value.DryRun,
                    result.Value.ThreadsFound,
                    result.Value.EmailsFound,
                    result.Value.ThreadsRepaired,
                    result.Value.EmailsMoved,
                    result.Value.ThreadsCreated,
                    ThreadsFailed = result.Value.FailedThreadIds.Count,
                },
                logger
            );
        return result;
    }

    private static async Task<Result<RepairCrossCustomerThreadsReport>> RunAsync(
        RepairCrossCustomerThreadsCommand command,
        IIncomingEmailRepository incomingEmails,
        IMessageBus bus,
        ILogger<RepairCrossCustomerThreadsCommand> logger,
        CancellationToken ct
    )
    {
        // Se valida antes de tocar correos.
        if (command.TenantId == Guid.Empty)
            return Result.Failure<RepairCrossCustomerThreadsReport>(
                new Error("Validation.Failed", "tenantId is required.")
            );
        var reason = command.Reason?.Trim() ?? "";
        if (reason.Length is < MinReasonLength or > MaxReasonLength)
            return Result.Failure<RepairCrossCustomerThreadsReport>(
                new Error(
                    "Validation.Failed",
                    $"A reason of {MinReasonLength} to {MaxReasonLength} characters is required."
                )
            );

        logger.LogInformation(
            "Cross-customer thread repair requested for tenant {TenantId} (dryRun {DryRun}). Reason: {Reason}",
            command.TenantId,
            command.DryRun,
            reason
        );
        return Result.Success(await RepairAsync(command, incomingEmails, bus, logger, ct));
    }

    private static async Task<RepairCrossCustomerThreadsReport> RepairAsync(
        RepairCrossCustomerThreadsCommand command,
        IIncomingEmailRepository incomingEmails,
        IMessageBus bus,
        ILogger<RepairCrossCustomerThreadsCommand> logger,
        CancellationToken ct
    )
    {
        var foreign = await incomingEmails.ListInForeignThreadsAsync(command.TenantId, ct);
        var threadIds = foreign
            .GroupBy(e => e.EmailThreadId)
            .OrderBy(g => g.Min(e => e.ReceivedAtUtc))
            .Select(g => g.Key)
            .ToList();
        if (command.DryRun || threadIds.Count == 0)
            return new RepairCrossCustomerThreadsReport(command.DryRun, threadIds.Count, foreign.Count, 0, 0, 0, []);

        var repaired = 0;
        var moved = 0;
        var created = 0;
        var failed = new List<Guid>();
        foreach (var threadId in threadIds)
        {
            try
            {
                var unit = await bus.InvokeAsync<RepairCrossCustomerThreadResult>(
                    new RepairCrossCustomerThreadCommand(command.TenantId, threadId),
                    ct
                );
                if (unit.MovedEmails > 0)
                    repaired++;
                moved += unit.MovedEmails;
                created += unit.CreatedThreads;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger.LogError(ex, "Cross-customer repair failed for thread {ThreadId}; it can be retried.", threadId);
                failed.Add(threadId);
            }
        }

        logger.LogInformation(
            "Cross-customer thread repair for tenant {TenantId}: {Repaired} of {Found} threads, {Moved} emails moved, {Created} threads created, {Failed} failed.",
            command.TenantId,
            repaired,
            threadIds.Count,
            moved,
            created,
            failed.Count
        );
        return new RepairCrossCustomerThreadsReport(
            false,
            threadIds.Count,
            foreign.Count,
            repaired,
            moved,
            created,
            failed
        );
    }
}
