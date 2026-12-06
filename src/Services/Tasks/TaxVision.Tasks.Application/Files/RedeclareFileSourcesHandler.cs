using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using TaxVision.Tasks.Application.Platform;
using Wolverine;
using Wolverine.Attributes;

namespace TaxVision.Tasks.Application.Files;

/// <summary>Reposición de plataforma: una corrida por oficina, con motivo. Idempotente.</summary>
public sealed record RedeclareFileSourcesCommand(
    Guid TenantId,
    bool DryRun,
    string Reason,
    PlatformOperatorStamp? Operator = null
);

/// <summary>Sin transacción envolvente: cada página publica y confirma en su propia transacción con outbox.</summary>
public static class RedeclareFileSourcesHandler
{
    public const int MinReasonLength = 10;
    public const int MaxReasonLength = 500;

    // Al terminar (también en simulación) se publica el registro de auditoría, solo con conteos.
    [NonTransactional]
    public static async Task<Result<RedeclareFileSourcesReport>> Handle(
        RedeclareFileSourcesCommand command,
        IFileSourceRedeclarer redeclarer,
        IMessageBus bus,
        ILogger<RedeclareFileSourcesCommand> logger,
        CancellationToken ct
    )
    {
        var result = await RunAsync(command, redeclarer, logger, ct);
        if (result.IsSuccess)
            await TasksOperatorAudit.RecordRepairAsync(
                bus,
                command.Operator,
                TasksOperatorAudit.FileSourcesRedeclared,
                TasksOperatorAudit.RepairResource,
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

    private static async Task<Result<RedeclareFileSourcesReport>> RunAsync(
        RedeclareFileSourcesCommand command,
        IFileSourceRedeclarer redeclarer,
        ILogger<RedeclareFileSourcesCommand> logger,
        CancellationToken ct
    )
    {
        // Se valida antes de tocar datos.
        if (command.TenantId == Guid.Empty)
            return Result.Failure<RedeclareFileSourcesReport>(new Error("Validation.Failed", "tenantId is required."));
        var reason = command.Reason?.Trim() ?? "";
        if (reason.Length is < MinReasonLength or > MaxReasonLength)
            return Result.Failure<RedeclareFileSourcesReport>(
                new Error(
                    "Validation.Failed",
                    $"A reason of {MinReasonLength} to {MaxReasonLength} characters is required."
                )
            );

        logger.LogInformation(
            "Redeclaring task file sources for tenant {TenantId} (dryRun {DryRun}). Reason: {Reason}",
            command.TenantId,
            command.DryRun,
            reason
        );
        return Result.Success(await redeclarer.RedeclareAsync(command.TenantId, command.DryRun, ct));
    }
}
