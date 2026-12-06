using BuildingBlocks.Common;
using BuildingBlocks.Results;
using TaxVision.PaymentApp.Domain.ValueObjects;
using TaxVision.PaymentApp.Domain.Webhooks;

namespace TaxVision.PaymentApp.Application.Admin.Queries;

/// <summary>Webhooks fallidos, rechazados, viejos o en revisión (NEW-PAY-11). Sin estados pide todos esos.</summary>
public sealed record ListFailedWebhooksAdminQuery(
    IReadOnlyList<WebhookEventStatus>? Statuses,
    PaymentProviderCode? Provider,
    DateTime? FromUtc,
    DateTime? ToUtc,
    int Page = 1,
    int PageSize = 50
);

/// <summary>Sin payload crudo ni cabecera de firma.</summary>
public sealed record WebhookEventAdminResponse(
    Guid WebhookEventId,
    string ProviderCode,
    string ProviderEventId,
    string EventType,
    string Status,
    string? ProcessingError,
    DateTime ReceivedAtUtc,
    DateTime? ProcessedAtUtc,
    Guid? PaymentId,
    Guid? TenantId
);

public static class ListFailedWebhooksAdminHandler
{
    public const int MaxPageSize = 100;
    private const int MaxErrorLength = 500;

    public static readonly IReadOnlyList<WebhookEventStatus> ProblemStatuses =
    [
        WebhookEventStatus.Rejected,
        WebhookEventStatus.Failed,
        WebhookEventStatus.Stale,
        WebhookEventStatus.NeedsReview,
    ];

    public static async Task<Result<PagedResult<WebhookEventAdminResponse>>> Handle(
        ListFailedWebhooksAdminQuery query,
        ISaaSPaymentAdminReader reader,
        CancellationToken ct
    )
    {
        var page = Math.Max(1, query.Page);
        var size = Math.Clamp(query.PageSize, 1, MaxPageSize);
        // Solo estados con problema: un estado aplicado nunca sale por aquí.
        var statuses = query.Statuses is { Count: > 0 }
            ? ProblemStatuses.Where(query.Statuses.Contains).ToList()
            : ProblemStatuses.ToList();
        if (statuses.Count == 0)
            return Result.Success(new PagedResult<WebhookEventAdminResponse>([], page, size, 0));

        var (rows, total) = await reader.SearchWebhooksAsync(
            new WebhookEventAdminFilter(statuses, query.Provider, query.FromUtc, query.ToUtc),
            page,
            size,
            ct
        );

        var items = rows.Select(r => new WebhookEventAdminResponse(
                r.Id,
                r.Provider.ToString(),
                r.ProviderEventId,
                r.EventType,
                r.Status.ToString(),
                r.ProcessingError is { Length: > MaxErrorLength } error ? error[..MaxErrorLength] : r.ProcessingError,
                r.ReceivedAtUtc,
                r.ProcessedAtUtc,
                r.PaymentId,
                r.TenantId
            ))
            .ToList();
        return Result.Success(new PagedResult<WebhookEventAdminResponse>(items, page, size, total));
    }
}
