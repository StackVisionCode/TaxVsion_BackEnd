using BuildingBlocks.Common;
using BuildingBlocks.Results;
using Wolverine;

namespace TaxVision.Tasks.Application.Platform;

public static class ListFormRevealAuditHandler
{
    /// <summary>Lectura sensible: si el registro del operador no se puede armar, no se devuelve nada.</summary>
    public static async Task<Result<PagedResult<FormRevealAuditEntryResponse>>> Handle(
        ListFormRevealAuditQuery query,
        ITasksPlatformReadService reader,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var page = await reader.ListRevealAuditAsync(query.TenantId, query.Page, query.Size, ct);
        var record = TasksOperatorAudit.BuildSensitiveRead(
            query.Operator,
            TasksOperatorAudit.RevealAuditRead,
            TasksOperatorAudit.RevealAuditResource,
            query.TenantId,
            after: new
            {
                page.Page,
                page.Size,
                Returned = page.Items.Count,
            }
        );
        if (record.IsFailure)
            return Result.Failure<PagedResult<FormRevealAuditEntryResponse>>(record.Error);

        await TasksOperatorAudit.PublishAsync(bus, record.Value);
        return Result.Success(page);
    }
}
