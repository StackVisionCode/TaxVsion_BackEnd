using BuildingBlocks.Common;
using BuildingBlocks.Results;
using Wolverine;

namespace TaxVision.Customer.Application.Platform;

public static class ListCustomerRevealAuditHandler
{
    /// <summary>Lectura sensible: si el registro del operador no se puede armar, no se devuelve nada.</summary>
    public static async Task<Result<PagedResult<CustomerRevealAuditEntryResponse>>> Handle(
        ListCustomerRevealAuditQuery query,
        ICustomerPlatformReadService reader,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var page = await reader.ListRevealAuditAsync(query.TenantId, query.Page, query.Size, ct);
        var record = CustomerOperatorAudit.BuildSensitiveRead(
            query.Operator,
            CustomerOperatorAudit.RevealAuditRead,
            CustomerOperatorAudit.RevealAuditResource,
            query.TenantId,
            after: new
            {
                page.Page,
                page.Size,
                Returned = page.Items.Count,
            }
        );
        if (record.IsFailure)
            return Result.Failure<PagedResult<CustomerRevealAuditEntryResponse>>(record.Error);

        await CustomerOperatorAudit.PublishAsync(bus, record.Value);
        return Result.Success(page);
    }
}
