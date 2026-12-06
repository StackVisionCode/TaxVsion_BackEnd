using BuildingBlocks.Common;
using BuildingBlocks.Results;
using TaxVision.Auth.Application.Abstractions;

namespace TaxVision.Auth.Application.Operators.Queries;

public sealed record PlatformOperatorRoleResponse(Guid Id, string Name);

/// <summary>
/// Operador de plataforma (DV2-14): sin datos de oficinas y nunca la IP. V2-F4-L05 agrega Owner, cuenta de emergencia,
/// último acceso completo, alta y estado del aviso §7216 (<c>Signed</c>/<c>Outdated</c>/<c>Missing</c>; null con la
/// bandera apagada).
/// </summary>
public sealed record PlatformOperatorResponse(
    Guid Id,
    string Name,
    string LastName,
    string Email,
    bool IsActive,
    string Status,
    bool MfaEnabled,
    DateOnly? LastAccessDate,
    IReadOnlyList<PlatformOperatorRoleResponse> Roles,
    bool IsOwner,
    bool IsBreakGlass,
    DateTime? BreakGlassExpiresAtUtc,
    DateTime? BreakGlassReviewedAtUtc,
    DateTime? LastAccessAtUtc,
    DateTime CreatedAtUtc,
    string? AttestationStatus
);

public sealed record ListPlatformOperatorsQuery(
    int Page = 1,
    int Size = 20,
    string? Search = null,
    bool? IsActive = null
);

public sealed record GetPlatformOperatorQuery(Guid UserId);

public static class ListPlatformOperatorsHandler
{
    public const int MaxPageSize = 100;

    public static Task<PagedResult<PlatformOperatorResponse>> Handle(
        ListPlatformOperatorsQuery query,
        IPlatformOperatorDirectory directory,
        CancellationToken ct
    ) =>
        directory.ListAsync(
            Math.Max(1, query.Page),
            Math.Clamp(query.Size, 1, MaxPageSize),
            query.Search,
            query.IsActive,
            ct
        );
}

public static class GetPlatformOperatorHandler
{
    public static readonly Error NotFound = new("User.NotFound", "Operator was not found.");

    public static async Task<Result<PlatformOperatorResponse>> Handle(
        GetPlatformOperatorQuery query,
        IPlatformOperatorDirectory directory,
        CancellationToken ct
    )
    {
        var found = await directory.GetAsync(query.UserId, ct);
        return found is null ? Result.Failure<PlatformOperatorResponse>(NotFound) : Result.Success(found);
    }
}
