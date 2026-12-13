using BuildingBlocks.Persistence;
using Microsoft.Extensions.Logging;
using TaxVision.Postmaster.Domain.Feedback;

namespace TaxVision.Postmaster.Application.Engagement;

/// <summary>D-56: la oficina enciende o apaga el registro de aperturas y clics. No borra lo ya guardado.</summary>
public sealed record SetEngagementTrackingCommand(Guid TenantId, Guid ByUserId, bool Enabled, DateTime NowUtc);

public static class SetEngagementTrackingHandler
{
    public static async Task<EngagementTrackingDto> Handle(
        SetEngagementTrackingCommand command,
        IEngagementTrackingRepository repository,
        IUnitOfWork unitOfWork,
        ILogger logger,
        CancellationToken ct
    )
    {
        var setting = await repository.GetAsync(command.TenantId, ct);
        if (setting is null)
        {
            setting = EngagementTrackingSetting.Create(command.TenantId, command.ByUserId, command.NowUtc);
            await repository.AddAsync(setting, ct);
        }
        setting.Change(command.Enabled, command.ByUserId, command.NowUtc);
        await unitOfWork.SaveChangesAsync(ct);
        logger.LogInformation(
            "Engagement tracking for tenant {TenantId} set to {Enabled} by {UserId}.",
            command.TenantId,
            command.Enabled,
            command.ByUserId
        );
        return new EngagementTrackingDto(setting.Enabled);
    }
}
