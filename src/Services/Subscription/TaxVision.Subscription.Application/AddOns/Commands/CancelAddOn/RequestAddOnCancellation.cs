using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.AddOns.TierChange;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Plans;
using Wolverine;
using Wolverine.Attributes;

namespace TaxVision.Subscription.Application.AddOns.Commands.CancelAddOn;

/// <summary>
/// La oficina cancela un add-on. Si es de almacenamiento y sus archivos no caben sin él, hace falta
/// <paramref name="AcceptStorageOverflow"/>: los GB se quitan al momento.
/// </summary>
public sealed record RequestAddOnCancellationCommand(
    Guid TenantId,
    Guid TenantAddOnId,
    string Reason,
    Guid RequestedByUserId,
    bool AcceptStorageOverflow
);

/// <summary>Orquesta sin transacción: mide el espacio en CloudStorage antes de escribir (BB-8).</summary>
public static class RequestAddOnCancellationHandler
{
    public static readonly Error NeedsConfirmation = new(
        "AddOn.CancelStorageNeedsConfirmation",
        "Your files don't fit without this storage. Confirm to cancel it anyway: you won't be able to save new files until you free up space."
    );

    [NonTransactional]
    public static async Task<Result> Handle(
        RequestAddOnCancellationCommand command,
        ITenantAddOnRepository tenantAddOns,
        IAddOnDefinitionRepository definitions,
        ISubscriberMigrationReads offices,
        IStorageUsageClient usage,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        if (!command.AcceptStorageOverflow)
        {
            var fits = await EnsureFitsWithoutAsync(command, tenantAddOns, definitions, offices, usage, ct);
            if (fits.IsFailure)
                return fits;
        }

        return await bus.InvokeAsync<Result>(
            new CancelAddOnCommand(command.TenantId, command.TenantAddOnId, command.Reason, command.RequestedByUserId),
            ct
        );
    }

    private static async Task<Result> EnsureFitsWithoutAsync(
        RequestAddOnCancellationCommand command,
        ITenantAddOnRepository tenantAddOns,
        IAddOnDefinitionRepository definitions,
        ISubscriberMigrationReads offices,
        IStorageUsageClient usage,
        CancellationToken ct
    )
    {
        // Lo que no existe o no está activo lo rechaza el comando de cancelar.
        var addOn = await tenantAddOns.GetByIdAsync(command.TenantAddOnId, command.TenantId, ct);
        if (addOn is not { Status: AddOnStatus.Active })
            return Result.Success();

        var definition = await definitions.GetByIdAsync(addOn.AddOnDefinitionId, ct);
        var bytes = definition is null ? 0 : AddOnTierChangePolicy.StorageBytes(definition) * addOn.Quantity;
        if (bytes == 0)
            return Result.Success();

        var holdings = (await offices.GetHoldingsAsync([command.TenantId], ct))[command.TenantId];
        if (holdings.OverriddenKeys.Contains(CommercialTerms.StorageMaxBytesKey))
            return Result.Success();

        var used = await usage.GetUsedBytesAsync(command.TenantId, ct);
        if (used is null || holdings.SnapshotStorageMaxBytes is not { } maxBytes)
            return Result.Failure(AddOnTierChangeStorage.UsageUnavailable);
        return used > maxBytes - bytes ? Result.Failure(NeedsConfirmation) : Result.Success();
    }
}
