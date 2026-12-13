using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Tasks.ClientForms.Application.Common;
using TaxVision.Tasks.ClientForms.Application.Participants.Abstractions;
using TaxVision.Tasks.ClientForms.Domain.Participants;
using Wolverine;

namespace TaxVision.Tasks.ClientForms.Application.Settings;

public sealed record SetIntakeLinkDefaultsCommand(
    Guid ByUserId,
    int LifetimeDays,
    int MaxSubmissions,
    DateTime NowUtc,
    PlatformOperatorStamp? Operator = null
);

public static class SetIntakeLinkDefaultsHandler
{
    public static async Task<Result<IntakeLinkDefaultsResponse>> Handle(
        SetIntakeLinkDefaultsCommand command,
        IIntakeLinkDefaultsRepository repository,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var stored = await repository.GetAsync(ct);
        var defaults = stored ?? IntakeLinkDefaults.Initial();
        // Se arma antes de cambiar (Wolverine guarda aunque el handler falle después).
        var record = ClientFormsOperatorAudit.Build(
            command.Operator,
            ClientFormsOperatorAudit.IntakeLinkDefaultsChanged,
            ClientFormsOperatorAudit.IntakeLinkDefaultsResource,
            IntakeLinkDefaults.SingletonId.ToString(),
            before: new { defaults.LifetimeDays, defaults.MaxSubmissions },
            after: new { command.LifetimeDays, command.MaxSubmissions }
        );
        if (record.IsFailure)
            return Result.Failure<IntakeLinkDefaultsResponse>(record.Error);

        var changed = defaults.Change(command.LifetimeDays, command.MaxSubmissions, command.ByUserId, command.NowUtc);
        if (changed.IsFailure)
            return Result.Failure<IntakeLinkDefaultsResponse>(changed.Error);
        if (stored is null)
            repository.Add(defaults);

        await unitOfWork.SaveChangesAsync(ct);
        await ClientFormsOperatorAudit.PublishAsync(bus, record.Value);
        return Result.Success(IntakeLinkDefaultsResponse.From(defaults));
    }
}
