using BuildingBlocks.Common;
using BuildingBlocks.Results;

namespace TaxVision.PaymentClient.Application.Admin.Queries;

/// <summary>Cómo está la oficina para cobrar en línea a sus clientes.</summary>
public enum OfficePaymentSetup
{
    /// <summary>Sin ningún proveedor.</summary>
    None = 0,

    /// <summary>Tiene proveedores, pero ninguno activo.</summary>
    Incomplete = 1,

    /// <summary>Al menos un proveedor activo.</summary>
    Ready = 2,
}

/// <summary>Proveedores de pago que cada oficina configuró en el CRM. Solo lectura y sin claves.</summary>
public sealed record ListOfficePaymentProvidersQuery(Guid? TenantId, OfficePaymentSetup? Setup, int Page, int PageSize);

public sealed record OfficePaymentProvidersResponse(
    Guid TenantId,
    string Name,
    string Setup,
    IReadOnlyList<OfficePaymentProviderResponse> Providers
);

/// <summary>Las claves nunca salen: solo si están guardadas. <see cref="TestMode"/>: claves de prueba del proveedor.</summary>
public sealed record OfficePaymentProviderResponse(
    string ProviderCode,
    string Mode,
    bool IsActive,
    bool HasSecretKey,
    bool HasWebhookSecret,
    string? WebhookSetup,
    bool TestMode,
    string StatementDescriptor,
    DateTime? FirstActivatedAtUtc,
    DateTime UpdatedAtUtc
);

/// <summary>Lectura cross-tenant de la consola; la implementa Infrastructure.</summary>
public interface IOfficePaymentProvidersReader
{
    /// <summary>Sin <paramref name="tenantId"/>: oficinas abiertas, y las cerradas que aún tengan proveedores.</summary>
    Task<(IReadOnlyList<OfficePaymentProvidersResponse> Items, int TotalCount)> ListAsync(
        Guid? tenantId,
        OfficePaymentSetup? setup,
        int page,
        int pageSize,
        CancellationToken ct = default
    );
}

public static class ListOfficePaymentProvidersHandler
{
    public const int MaxPageSize = 100;

    public static async Task<Result<PagedResult<OfficePaymentProvidersResponse>>> Handle(
        ListOfficePaymentProvidersQuery query,
        IOfficePaymentProvidersReader reader,
        CancellationToken ct
    )
    {
        var page = Math.Max(query.Page, 1);
        var size = Math.Clamp(query.PageSize, 1, MaxPageSize);
        var (items, totalCount) = await reader.ListAsync(query.TenantId, query.Setup, page, size, ct);
        return Result.Success(new PagedResult<OfficePaymentProvidersResponse>(items, page, size, totalCount));
    }
}
