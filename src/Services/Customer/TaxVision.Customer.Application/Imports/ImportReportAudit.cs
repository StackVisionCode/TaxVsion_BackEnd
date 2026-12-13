using BuildingBlocks.Persistence;
using TaxVision.Customer.Application.Abstractions;
using TaxVision.Customer.Domain.Audit;

namespace TaxVision.Customer.Application.Imports;

/// <summary>F3-02 (SP-18): el reporte de una importación lleva nombres; se registra quién lo baja, sin su contenido.</summary>
public static class ImportReportAudit
{
    public static async Task RecordDownloadAsync(
        ICustomerAuditWriter audit,
        IUnitOfWork unitOfWork,
        Guid tenantId,
        Guid userId,
        Guid importId,
        string format,
        string? ipAddress,
        string? userAgent,
        string correlationId,
        DateTime nowUtc,
        CancellationToken ct
    )
    {
        var log = CustomerAuditLog.Create(
            tenantId,
            Guid.Empty,
            userId,
            CustomerAuditAction.ImportReportDownloaded,
            "granted",
            ipAddress,
            userAgent,
            correlationId,
            $"{{\"importId\":\"{importId}\",\"format\":\"{(format == "csv" ? "csv" : "json")}\"}}",
            nowUtc
        );
        await audit.AddAsync(log, ct);
        await unitOfWork.SaveChangesAsync(ct);
    }
}
