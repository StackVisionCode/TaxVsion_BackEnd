using BuildingBlocks.Results;

namespace TaxVision.PaymentApp.Application.Admin.Queries;

/// <summary>Métodos de pago guardados de una oficina, enmascarados (NEW-PAY-03).</summary>
public sealed record ListTenantPaymentMethodsAdminQuery(Guid TenantId);

/// <summary>Marca, últimos 4, vencimiento y proveedor. Nunca la referencia del método en el proveedor.</summary>
public sealed record SavedPaymentMethodAdminResponse(
    Guid Id,
    string ProviderCode,
    string Brand,
    string Last4,
    int ExpMonth,
    int ExpYear,
    bool IsDefault,
    bool ExpiresWithin30Days
);

public static class ListTenantPaymentMethodsAdminHandler
{
    public static async Task<Result<IReadOnlyList<SavedPaymentMethodAdminResponse>>> Handle(
        ListTenantPaymentMethodsAdminQuery query,
        ISaaSPaymentAdminReader reader,
        CancellationToken ct
    )
    {
        var cutoff = DateTime.UtcNow.AddDays(30);
        var rows = await reader.ListSavedMethodsAsync(query.TenantId, ct);

        IReadOnlyList<SavedPaymentMethodAdminResponse> methods = rows.Where(r => !r.Method.IsDetached)
            .OrderByDescending(r => r.Method.IsDefault)
            .ThenByDescending(r => r.Method.CreatedAtUtc)
            .Select(r => new SavedPaymentMethodAdminResponse(
                r.Method.Id,
                r.Provider.ToString(),
                r.Method.Brand,
                r.Method.Last4,
                r.Method.ExpMonth,
                r.Method.ExpYear,
                r.Method.IsDefault,
                r.Method.ExpYear > 0 && r.Method.ExpMonth is >= 1 and <= 12 && r.Method.ExpiresBefore(cutoff)
            ))
            .ToList();
        return Result.Success(methods);
    }
}
