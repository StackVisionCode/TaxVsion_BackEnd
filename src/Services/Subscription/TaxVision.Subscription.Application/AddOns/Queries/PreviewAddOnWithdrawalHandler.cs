using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Abstractions;

namespace TaxVision.Subscription.Application.AddOns.Queries;

/// <summary>Cuenta, entre todas las oficinas, quién tiene vigente el add-on que se quiere retirar.</summary>
public static class PreviewAddOnWithdrawalHandler
{
    public static async Task<Result<AddOnWithdrawalPreview>> Handle(
        PreviewAddOnWithdrawalQuery query,
        IAddOnDefinitionRepository addOnDefinitions,
        IPriceHoldingsAcrossTenants holdings,
        CancellationToken ct
    )
    {
        var definition = await addOnDefinitions.GetByIdAsync(query.AddOnDefinitionId, ct);
        if (definition is null)
            return Result.Failure<AddOnWithdrawalPreview>(new Error("AddOn.NotFound", "Add-on does not exist."));

        var live = await holdings.ListLiveAddOnsAsync(definition.Id, ct);
        return Result.Success(
            new AddOnWithdrawalPreview(
                definition.Id,
                definition.Code.Value,
                live.Select(addOn => addOn.TenantId).Distinct().Count(),
                live.Sum(addOn => addOn.Quantity),
                CutsAccess: false
            )
        );
    }
}
