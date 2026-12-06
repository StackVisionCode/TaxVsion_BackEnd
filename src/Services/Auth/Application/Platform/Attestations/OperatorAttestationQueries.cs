using BuildingBlocks.Results;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.Platform;

namespace TaxVision.Auth.Application.Platform.Attestations;

public sealed record GetCurrentOperatorNoticeQuery(Guid UserId);

public sealed record CurrentOperatorNoticeResponse(
    Guid VersionId,
    int Version,
    string Text,
    string ContentHash,
    DateTime PublishedAtUtc,
    bool Signed,
    DateTime? SignedAtUtc
);

public sealed record ListOperatorAttestationsQuery;

public static class OperatorAttestationStatuses
{
    public const string Signed = "Signed";
    public const string Outdated = "Outdated";
    public const string Missing = "Missing";
}

public sealed record OperatorAttestationStatusItem(
    Guid UserId,
    string Name,
    string LastName,
    string Email,
    string Status,
    Guid? AttestationId,
    int? SignedVersion,
    DateTime? SignedAtUtc,
    string? TypedFullName,
    bool? LocatedInUnitedStates,
    string? IpMasked,
    DateTime? LocationCorrectedAtUtc
);

public sealed record OperatorAttestationsResponse(
    int? CurrentVersion,
    IReadOnlyList<OperatorAttestationStatusItem> Items
);

public sealed record ListOperatorNoticesQuery;

public sealed record OperatorNoticeItem(
    Guid Id,
    int? Version,
    string Status,
    string Text,
    string ContentHash,
    Guid AuthorUserId,
    DateTime CreatedAtUtc,
    Guid? PublishedByUserId,
    DateTime? PublishedAtUtc
);

/// <summary>El aviso vigente para quien lo va a firmar, y si ya lo firmó.</summary>
public static class GetCurrentOperatorNoticeHandler
{
    public static async Task<Result<CurrentOperatorNoticeResponse>> Handle(
        GetCurrentOperatorNoticeQuery query,
        IOperatorNoticeRepository notices,
        IOperatorAttestationRepository attestations,
        CancellationToken ct
    )
    {
        var current = await notices.GetCurrentAsync(ct);
        if (current is null)
            return Result.Failure<CurrentOperatorNoticeResponse>(OperatorNoticeErrors.NoneCurrent);

        var signed = await attestations.FindAsync(query.UserId, current.Id, ct);
        return Result.Success(
            new CurrentOperatorNoticeResponse(
                current.Id,
                current.Version!.Value,
                current.Text,
                current.ContentHash,
                current.PublishedAtUtc!.Value,
                signed is not null,
                signed?.SignedAtUtc
            )
        );
    }
}

/// <summary>Estado de firma de cada operador activo frente a la versión vigente.</summary>
public static class ListOperatorAttestationsHandler
{
    public static async Task<OperatorAttestationsResponse> Handle(
        ListOperatorAttestationsQuery query,
        IOperatorNoticeRepository notices,
        IOperatorAttestationRepository attestations,
        CancellationToken ct
    )
    {
        var current = await notices.GetCurrentAsync(ct);
        var rows = await attestations.ListOperatorsAsync(ct);
        var items = rows.Select(row =>
            {
                var latest = row.Latest;
                var status =
                    latest is null ? OperatorAttestationStatuses.Missing
                    : current is not null && latest.NoticeVersionId == current.Id ? OperatorAttestationStatuses.Signed
                    : OperatorAttestationStatuses.Outdated;
                return new OperatorAttestationStatusItem(
                    row.UserId,
                    row.Name,
                    row.LastName,
                    row.Email,
                    status,
                    latest?.Id,
                    latest?.NoticeVersion,
                    latest?.SignedAtUtc,
                    latest?.TypedFullName,
                    latest?.LocatedInUnitedStates,
                    latest?.IpMasked,
                    latest?.LocationCorrectedAtUtc
                );
            })
            .ToList();
        return new OperatorAttestationsResponse(current?.Version, items);
    }
}

/// <summary>Borradores y versiones publicadas, la más nueva primero.</summary>
public static class ListOperatorNoticesHandler
{
    public static async Task<IReadOnlyList<OperatorNoticeItem>> Handle(
        ListOperatorNoticesQuery query,
        IOperatorNoticeRepository notices,
        CancellationToken ct
    ) =>
        (await notices.ListAsync(ct))
            .Select(notice => new OperatorNoticeItem(
                notice.Id,
                notice.Version,
                notice.Status.ToString(),
                notice.Text,
                notice.ContentHash,
                notice.AuthorUserId,
                notice.CreatedAtUtc,
                notice.PublishedByUserId,
                notice.PublishedAtUtc
            ))
            .ToList();
}
