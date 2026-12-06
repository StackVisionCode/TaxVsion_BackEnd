using BuildingBlocks.Common;
using TaxVision.Auth.Application.Operators.Queries;

namespace TaxVision.Auth.Application.Abstractions;

/// <summary>Lectura de los operadores de la oficina de plataforma. El tenant es fijo: nunca sale del llamador.</summary>
public interface IPlatformOperatorDirectory
{
    Task<PagedResult<PlatformOperatorResponse>> ListAsync(
        int page,
        int size,
        string? search,
        bool? isActive,
        CancellationToken ct
    );

    Task<PlatformOperatorResponse?> GetAsync(Guid userId, CancellationToken ct);
}
