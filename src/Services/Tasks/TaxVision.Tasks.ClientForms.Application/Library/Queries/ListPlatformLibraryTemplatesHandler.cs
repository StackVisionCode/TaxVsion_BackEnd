using TaxVision.Tasks.ClientForms.Application.Templates.Abstractions;

namespace TaxVision.Tasks.ClientForms.Application.Library.Queries;

public sealed record ListPlatformLibraryTemplatesQuery;

public static class ListPlatformLibraryTemplatesHandler
{
    public static async Task<IReadOnlyList<PlatformLibraryTemplateResponse>> Handle(
        ListPlatformLibraryTemplatesQuery query,
        IFormLibraryRepository library,
        CancellationToken ct
    )
    {
        var templates = await library.ListPlatformTemplatesAsync(ct);
        return
        [
            .. templates
                .OrderBy(template => template.Name.Value, StringComparer.OrdinalIgnoreCase)
                .Select(template =>
                {
                    var last = template.Reviews.MaxBy(review => review.ReviewedAtUtc);
                    return new PlatformLibraryTemplateResponse(
                        template.Id,
                        template.Name.Value,
                        template.Description?.Value,
                        template.Purpose,
                        template.Status,
                        template.LatestVersionNumber,
                        template.LibraryKey,
                        template.IsLibraryListed,
                        template.Reviews.Count,
                        last is null
                            ? null
                            : new LibraryReviewSummaryResponse(
                                last.ReviewedVersionNumber,
                                last.ReviewerRole,
                                last.ReviewedAtUtc,
                                last.Note
                            )
                    );
                }),
        ];
    }
}
