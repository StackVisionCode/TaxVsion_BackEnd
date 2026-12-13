using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Tasks.Application.ClientRequests.Abstractions;
using TaxVision.Tasks.Application.Tasks.Abstractions;
using TaxVision.Tasks.Domain.ClientRequests;

namespace TaxVision.Tasks.Application.ClientRequests.Commands;

public enum ClientRequestResolution
{
    Accept = 1,
    Reject = 2,
    Cancel = 3,
}

public sealed record ResolveClientRequestCommand(
    Guid TenantId,
    Guid ByUserId,
    Guid ClientRequestId,
    ClientRequestResolution Resolution,
    string? Note,
    bool CanViewAll = false
);

/// <summary>
/// Cerrar el pedido es del preparador, no del cliente: subir un archivo no es haber mandado lo que
/// se pidió. Los tres desenlaces comparten handler porque comparten la misma comprobación previa y
/// difieren en una línea.
/// </summary>
public static class ResolveClientRequestHandler
{
    public static async Task<Result<ClientRequestResponse>> Handle(
        ResolveClientRequestCommand command,
        IClientRequestRepository requests,
        IUnitOfWork unitOfWork,
        ITaskCustomerAccess customers,
        CancellationToken ct
    )
    {
        var found = await requests.GetByIdAsync(command.TenantId, command.ClientRequestId, ct);
        if (found.IsFailure)
            return Result.Failure<ClientRequestResponse>(found.Error);

        var request = found.Value;
        // SP-02: de un cliente no asignado, la solicitud no existe para este empleado.
        if (
            !await customers.CanLinkAsync(
                command.TenantId,
                command.ByUserId,
                command.CanViewAll,
                request.CustomerId,
                ct
            )
        )
            return Result.Failure<ClientRequestResponse>(ClientRequestErrors.NotFound);
        var now = DateTime.UtcNow;

        var resolved = command.Resolution switch
        {
            ClientRequestResolution.Accept => request.Accept(command.ByUserId, command.Note, now),
            ClientRequestResolution.Reject => request.Reject(command.ByUserId, command.Note, now),
            _ => request.Cancel(command.ByUserId, command.Note, now),
        };
        if (resolved.IsFailure)
            return Result.Failure<ClientRequestResponse>(resolved.Error);

        await unitOfWork.SaveChangesAsync(ct);

        return Result.Success(ClientRequestResponse.From(request));
    }
}
