using BuildingBlocks.Results;
using TaxVision.CloudStorage.Domain.Legal;

namespace TaxVision.CloudStorage.Application.Legal;

/// <summary>
/// Aviso DMCA de una oficina para la consola: solo metadatos. Nunca el nombre del archivo, los datos del reclamante,
/// las descripciones, la contranotificación ni las notas de resolución.
/// </summary>
public sealed record DmcaNoticeListItem(
    Guid Id,
    Guid FileId,
    string Category,
    string Status,
    DateTime RegisteredAtUtc,
    DateTime? CounterNoticeSubmittedAtUtc,
    DateTime? ResolvedAtUtc
);

public sealed record DmcaNoticePage(IReadOnlyList<DmcaNoticeListItem> Items, int Page, int PageSize, int TotalCount);

/// <summary>Lectura de los avisos DMCA de una oficina, del más nuevo al más viejo.</summary>
public interface IDmcaNoticeListReader
{
    Task<DmcaNoticePage> ListAsync(
        Guid tenantId,
        DmcaNoticeStatus? status,
        int page,
        int pageSize,
        CancellationToken ct
    );
}

public static class DmcaListErrors
{
    public static readonly Error InvalidStatus = new(
        "DmcaNotice.InvalidStatusFilter",
        "Status must be Received, CounterNoticeSubmitted or Reinstated."
    );

    public static readonly Error InvalidPage = new("DmcaNotice.InvalidPage", "Page and pageSize must be positive.");
}

/// <summary>Avisos de la oficina <c>TenantId</c>; <c>Status</c> opcional. <c>PageSize</c> se recorta a 100.</summary>
public sealed record ListDmcaNoticesQuery(Guid TenantId, string? Status = null, int Page = 1, int PageSize = 25)
{
    public const int MaxPageSize = 100;
}

public static class ListDmcaNoticesHandler
{
    public static async Task<Result<DmcaNoticePage>> Handle(
        ListDmcaNoticesQuery query,
        IDmcaNoticeListReader reader,
        CancellationToken ct
    )
    {
        if (query.Page < 1 || query.PageSize < 1)
            return Result.Failure<DmcaNoticePage>(DmcaListErrors.InvalidPage);

        DmcaNoticeStatus? status = null;
        if (!string.IsNullOrWhiteSpace(query.Status))
        {
            if (
                !Enum.TryParse<DmcaNoticeStatus>(query.Status.Trim(), ignoreCase: true, out var parsed)
                || !Enum.IsDefined(parsed)
            )
                return Result.Failure<DmcaNoticePage>(DmcaListErrors.InvalidStatus);
            status = parsed;
        }

        var pageSize = Math.Min(query.PageSize, ListDmcaNoticesQuery.MaxPageSize);
        return Result.Success(await reader.ListAsync(query.TenantId, status, query.Page, pageSize, ct));
    }
}
