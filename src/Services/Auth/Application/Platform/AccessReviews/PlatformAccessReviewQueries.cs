using BuildingBlocks.Results;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.Platform;

namespace TaxVision.Auth.Application.Platform.AccessReviews;

public sealed record ListPlatformAccessReviewsQuery;

public sealed record GetPlatformAccessReviewQuery(Guid ReviewId);

public sealed record PlatformAccessReviewSummary(
    Guid Id,
    DateTime ReviewedAtUtc,
    Guid ReviewedByUserId,
    int KeepCount,
    int RevokeCount
);

public sealed record PlatformAccessReviewDecisionResponse(Guid UserId, string Decision, string? Note);

public sealed record PlatformAccessReviewDetail(
    Guid Id,
    DateTime ReviewedAtUtc,
    Guid ReviewedByUserId,
    string Reason,
    int KeepCount,
    int RevokeCount,
    IReadOnlyList<PlatformAccessReviewDecisionResponse> Decisions
);

/// <summary>Historial de revisiones, la más reciente primero.</summary>
public static class ListPlatformAccessReviewsHandler
{
    public static async Task<IReadOnlyList<PlatformAccessReviewSummary>> Handle(
        ListPlatformAccessReviewsQuery query,
        IPlatformAccessReviewRepository reviews,
        CancellationToken ct
    ) =>
        (await reviews.ListAsync(ct))
            .Select(review => new PlatformAccessReviewSummary(
                review.Id,
                review.ReviewedAtUtc,
                review.ReviewedByUserId,
                review.KeepCount,
                review.RevokeCount
            ))
            .ToList();
}

public static class GetPlatformAccessReviewHandler
{
    public static async Task<Result<PlatformAccessReviewDetail>> Handle(
        GetPlatformAccessReviewQuery query,
        IPlatformAccessReviewRepository reviews,
        CancellationToken ct
    )
    {
        var review = await reviews.GetAsync(query.ReviewId, ct);
        if (review is null)
            return Result.Failure<PlatformAccessReviewDetail>(PlatformAccessReviewErrors.NotFound);

        return Result.Success(
            new PlatformAccessReviewDetail(
                review.Id,
                review.ReviewedAtUtc,
                review.ReviewedByUserId,
                review.Reason,
                review.KeepCount,
                review.RevokeCount,
                review
                    .Decisions.Select(decision => new PlatformAccessReviewDecisionResponse(
                        decision.UserId,
                        decision.Decision.ToString(),
                        decision.Note
                    ))
                    .ToList()
            )
        );
    }
}
