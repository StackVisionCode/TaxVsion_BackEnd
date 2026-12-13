using BuildingBlocks.Common;
using BuildingBlocks.Messaging.TasksIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using BuildingBlocks.TimeZones;
using TaxVision.Tasks.Application.ClientRequests.Abstractions;
using TaxVision.Tasks.Application.Common.Abstractions;
using TaxVision.Tasks.Application.Projections.Abstractions;
using TaxVision.Tasks.Application.Tasks.Abstractions;
using TaxVision.Tasks.Domain.ClientRequests;
using Wolverine;

namespace TaxVision.Tasks.Application.ClientRequests.Commands;

public sealed record CreateClientRequestCommand(
    Guid TenantId,
    Guid ByUserId,
    Guid CustomerId,
    Guid? TaskId,
    string? Title,
    string? Details,
    DateTime? DueAtUtc,
    DateOnly? DueOn = null,
    bool CanViewAll = false
);

/// <summary>
/// La firma le pide algo al cliente. El título va en el idioma del cliente: es lo que va a leer en
/// su lista y en el correo.
/// </summary>
public static class CreateClientRequestHandler
{
    public static async Task<Result<ClientRequestResponse>> Handle(
        CreateClientRequestCommand command,
        IClientRequestRepository requests,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ICorrelationContext correlation,
        IOfficeTimeZone zones,
        ITaskCustomerAccess customers,
        ICustomerDirectoryRepository directory,
        ITaskRepository tasks,
        CancellationToken ct
    )
    {
        var target = await ValidateTargetAsync(command, customers, directory, tasks, ct);
        if (target.IsFailure)
            return Result.Failure<ClientRequestResponse>(target.Error);

        // La fecha civil manda (P4): vence al final de ese día en la oficina.
        var dueAtUtc = command.DueOn is { } civil
            ? LocalDay.EndUtc(civil, await zones.ResolveAsync(command.TenantId, ct))
            : command.DueAtUtc;
        var created = ClientRequest.Create(
            command.TenantId,
            command.CustomerId,
            command.ByUserId,
            command.TaskId,
            command.Title,
            command.Details,
            dueAtUtc,
            DateTime.UtcNow,
            command.DueOn
        );
        if (created.IsFailure)
            return Result.Failure<ClientRequestResponse>(created.Error);

        requests.Add(created.Value);

        await unitOfWork.SaveChangesAsync(ct);
        await bus.PublishAsync(BuildEvent(created.Value, correlation.CorrelationId));

        return Result.Success(ClientRequestResponse.From(created.Value));
    }

    // SP-02: el cliente es de la oficina y el empleado lo tiene asignado; la tarea, si viene, es de ese cliente.
    private static async Task<Result> ValidateTargetAsync(
        CreateClientRequestCommand command,
        ITaskCustomerAccess customers,
        ICustomerDirectoryRepository directory,
        ITaskRepository tasks,
        CancellationToken ct
    )
    {
        var visible =
            await directory.ExistsAsync(command.TenantId, command.CustomerId, ct)
            && await customers.CanLinkAsync(
                command.TenantId,
                command.ByUserId,
                command.CanViewAll,
                command.CustomerId,
                ct
            );
        if (!visible)
            return Result.Failure(ClientRequestErrors.CustomerNotVisible);
        if (command.TaskId is not { } taskId)
            return Result.Success();

        var task = await tasks.GetByIdAsync(command.TenantId, taskId, ct);
        return task.IsSuccess && task.Value.Reference.CustomerId == command.CustomerId
            ? Result.Success()
            : Result.Failure(ClientRequestErrors.TaskNotFound);
    }

    private static ClientRequestCreatedIntegrationEvent BuildEvent(ClientRequest request, string correlationId) =>
        new()
        {
            TenantId = request.TenantId,
            CorrelationId = correlationId,
            ClientRequestId = request.Id,
            CustomerId = request.CustomerId,
            TaskId = request.TaskId,
            Title = request.Title,
            Details = request.Details,
            DueAtUtc = request.DueAtUtc,
            DueOn = request.DueCivilDate,
            RequestedByUserId = request.RequestedByUserId,
        };
}
