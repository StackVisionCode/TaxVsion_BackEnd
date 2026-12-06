using BuildingBlocks.Persistence;
using BuildingBlocks.Results;

namespace TaxVision.Postmaster.Application.Suppression.Commands.RemoveSuppressionEntry;

public static class RemoveSuppressionEntryHandler
{
    public static async Task<Result> Handle(
        RemoveSuppressionEntryCommand cmd,
        ISuppressionListRepository repository,
        IUnitOfWork unitOfWork,
        CancellationToken ct
    )
    {
        var entry = await repository.GetByAddressAsync(cmd.TenantId, cmd.Address, ct);
        if (entry.IsFailure)
            return Result.Failure(new Error("SuppressionListEntry.NotFound", $"'{cmd.Address}' is not suppressed."));

        var removable = entry.Value.EnsureOfficeCanRemove();
        if (removable.IsFailure)
            return removable;

        await repository.RemoveAsync(cmd.TenantId, cmd.Address, ct);

        await unitOfWork.SaveChangesAsync(ct);
        return Result.Success();
    }
}
