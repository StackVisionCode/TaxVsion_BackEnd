using BuildingBlocks.Common;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.Platform;

namespace TaxVision.Auth.Application.Platform.Queries;

/// <summary>
/// F1-10 (PC-03): fila de "TaxOffix access" para la oficina. Sin notas, IP, identidad del operador ni antes/después
/// (D-21): solo qué se hizo, cuándo, en qué servicio y con qué ticket.
/// </summary>
public sealed record TaxOffixAccessEntryResponse(
    Guid Id,
    DateTime OccurredAtUtc,
    string Actor,
    string Action,
    string ResourceType,
    string ResourceId,
    string SourceService,
    bool IsSensitiveRead,
    string? TicketId
)
{
    public const string StaffActor = "TaxOffix";
    public const string SystemActor = "System";

    public static TaxOffixAccessEntryResponse From(PlatformAuditEntry entry) =>
        new(
            entry.Id,
            entry.OccurredAtUtc,
            entry.OperatorUserId == PlatformTenant.Id ? SystemActor : StaffActor,
            entry.Action,
            entry.ResourceType,
            entry.ResourceId,
            entry.SourceService,
            entry.IsSensitiveRead,
            entry.TicketId
        );
}

public sealed record ListTaxOffixAccessQuery(Guid TenantId, int Page = 1, int Size = 50);

public static class ListTaxOffixAccessHandler
{
    public const int MaxPageSize = 100;

    // Ni el reporte a NCMEC ni el bloqueo como prueba se muestran a la oficina (no alertar a quien subió el material).
    public static readonly IReadOnlyList<string> HiddenActions =
    [
        "cloudstorage.moderation.reported",
        "cloudstorage.moderation.ncmec_reported",
        "cloudstorage.moderation.file_found",
        "cloudstorage.moderation.evidence_blocked",
        "cloudstorage.moderation.evidence_unblocked",
    ];

    public static async Task<Result<PagedResult<TaxOffixAccessEntryResponse>>> Handle(
        ListTaxOffixAccessQuery query,
        IPlatformAuditReader reader,
        CancellationToken ct
    )
    {
        var filter = new PlatformAuditFilter(
            null,
            query.TenantId,
            null,
            null,
            null,
            PlatformOperatorActionOutcomes.Succeeded,
            HiddenActions
        );
        var page = await reader.ListAsync(filter, Math.Max(1, query.Page), Math.Clamp(query.Size, 1, MaxPageSize), ct);
        return Result.Success(
            new PagedResult<TaxOffixAccessEntryResponse>(
                page.Items.Select(TaxOffixAccessEntryResponse.From).ToList(),
                page.Page,
                page.Size,
                page.TotalCount
            )
        );
    }
}
