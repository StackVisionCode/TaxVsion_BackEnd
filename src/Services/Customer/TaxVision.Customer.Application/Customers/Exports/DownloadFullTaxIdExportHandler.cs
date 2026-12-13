using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Customer.Application.Abstractions;
using TaxVision.Customer.Domain.Audit;

namespace TaxVision.Customer.Application.Customers.Exports;

/// <summary>CP-08 (D-45): entrega el archivo del enlace y deja constancia de cada descarga.</summary>
public sealed record DownloadFullTaxIdExportCommand(
    string Token,
    string? IpAddress,
    string? UserAgent,
    string CorrelationId
);

public static class DownloadFullTaxIdExportHandler
{
    public static readonly Error NotFound = new("Export.NotFound", "This link is not valid or has expired.");

    public static async Task<Result<FullTaxIdExportFile>> Handle(
        DownloadFullTaxIdExportCommand command,
        IFullTaxIdExportStore store,
        ICustomerAuditWriter audit,
        IUnitOfWork unitOfWork,
        CancellationToken ct
    )
    {
        if (
            !FullTaxIdExportLinks.IsWellFormed(command.Token)
            || await store.FindAsync(FullTaxIdExportLinks.Hash(command.Token), ct) is not { } file
        )
            return Result.Failure<FullTaxIdExportFile>(NotFound);

        // La descarga es anónima: se anota con quien pidió el enlace y desde dónde se bajó.
        var log = CustomerAuditLog.Create(
            file.TenantId,
            Guid.Empty,
            file.RequestedByUserId,
            CustomerAuditAction.FullTaxIdsExportDownloaded,
            "granted",
            command.IpAddress,
            command.UserAgent,
            command.CorrelationId,
            details: null,
            DateTime.UtcNow
        );
        await audit.AddAsync(log, ct);
        await unitOfWork.SaveChangesAsync(ct);
        return Result.Success(file);
    }
}
