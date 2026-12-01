using BuildingBlocks.Results;

namespace TaxVision.Subscription.Domain.AddOns;

/// <summary>Cómo se vende y se presenta un add-on en borrador. Lo fija el PlatformAdmin al crearlo o editarlo.</summary>
public sealed record AddOnDraftSettings(
    bool AllowMultipleInstances,
    int? MaxQuantityPerPurchase,
    string? MutexGroup,
    AddOnPrerequisiteSet Prerequisites,
    string? DisplayCategory,
    int SortOrder
)
{
    public const int MaxQuantityLimit = 10_000;
    public const int MaxSortOrder = 10_000;
    public const int DisplayCategoryMaxLength = 50;

    public Result Validate()
    {
        if (MaxQuantityPerPurchase is { } max && (max < 1 || max > MaxQuantityLimit))
            return Fail("AddOn.InvalidMaxQuantity", "The maximum per purchase must be between 1 and 10000.");
        if (!AllowMultipleInstances && MaxQuantityPerPurchase is > 1)
            return Fail(
                "AddOn.MaxQuantityNeedsMultiple",
                "A maximum above 1 needs the add-on to allow buying more than one."
            );
        if (MutexGroup is not null && (MutexGroup.Length == 0 || MutexGroup.Length > 32))
            return Fail("AddOnDefinition.InvalidMutexGroup", "MutexGroup, when set, must be 1-32 characters.");
        if (
            DisplayCategory is not null
            && (DisplayCategory.Length == 0 || DisplayCategory.Length > DisplayCategoryMaxLength)
        )
            return Fail("AddOn.InvalidDisplayCategory", "The display category, when set, must be 1-50 characters.");
        return SortOrder is < 0 or > MaxSortOrder
            ? Fail("AddOn.InvalidSortOrder", "The sort order must be between 0 and 10000.")
            : Result.Success();
    }

    private static Result Fail(string code, string message) => Result.Failure(new Error(code, message));
}
