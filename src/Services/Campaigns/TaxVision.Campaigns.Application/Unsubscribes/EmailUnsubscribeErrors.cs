using BuildingBlocks.Results;

namespace TaxVision.Campaigns.Application.Unsubscribes;

public static class EmailUnsubscribeErrors
{
    public static readonly Error NotFound = new("EmailUnsubscribe.NotFound", "The unsubscribe link is not valid.");
}
