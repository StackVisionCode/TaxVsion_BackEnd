using BuildingBlocks.Persistence;
using TaxVision.Customer.Application.Abstractions;
using TaxVision.Customer.Domain.Audit;

namespace TaxVision.Customer.Application.Customers;

/// <summary>F3-02 (SP-35): queda quién abrió la ficha de un cliente y cuándo, sin copiar sus datos.</summary>
public static class CustomerRecordViewAudit
{
    public static async Task RecordAsync(
        ICustomerAuditWriter audit,
        IUnitOfWork unitOfWork,
        Guid tenantId,
        Guid userId,
        Guid customerId,
        string? ipAddress,
        string? userAgent,
        string correlationId,
        DateTime nowUtc,
        CancellationToken ct
    )
    {
        var log = CustomerAuditLog.Create(
            tenantId,
            customerId,
            userId,
            CustomerAuditAction.RecordViewed,
            "granted",
            ipAddress,
            userAgent,
            correlationId,
            null,
            nowUtc
        );
        await audit.AddAsync(log, ct);
        await unitOfWork.SaveChangesAsync(ct);
    }
}
