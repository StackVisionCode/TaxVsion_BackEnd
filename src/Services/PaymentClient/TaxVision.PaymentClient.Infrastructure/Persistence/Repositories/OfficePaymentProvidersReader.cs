using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.PaymentClient.Application.Admin.Queries;
using TaxVision.PaymentClient.Domain.ValueObjects;

namespace TaxVision.PaymentClient.Infrastructure.Persistence.Repositories;

/// <summary>Proveedores de pago por oficina para la consola. IgnoreQueryFilters deliberado: es cross-tenant.</summary>
public sealed class OfficePaymentProvidersReader(PaymentClientDbContext db) : IOfficePaymentProvidersReader
{
    public async Task<(IReadOnlyList<OfficePaymentProvidersResponse> Items, int TotalCount)> ListAsync(
        Guid? tenantId,
        OfficePaymentSetup? setup,
        int page,
        int pageSize,
        CancellationToken ct = default
    )
    {
        var configs = db.TenantPaymentConfigs.AsNoTracking().IgnoreQueryFilters();
        var offices = db
            .Tenants.AsNoTracking()
            .IgnoreQueryFilters()
            .Where(office => office.Kind != TenantKind.Platform);

        offices = tenantId is not null
            ? offices.Where(office => office.Id == tenantId)
            : offices.Where(office => office.IsActive || configs.Any(config => config.TenantId == office.Id));

        offices = setup switch
        {
            OfficePaymentSetup.None => offices.Where(office => !configs.Any(config => config.TenantId == office.Id)),
            OfficePaymentSetup.Incomplete => offices.Where(office =>
                configs.Any(config => config.TenantId == office.Id)
                && !configs.Any(config => config.TenantId == office.Id && config.IsActive)
            ),
            OfficePaymentSetup.Ready => offices.Where(office =>
                configs.Any(config => config.TenantId == office.Id && config.IsActive)
            ),
            _ => offices,
        };

        var total = await offices.CountAsync(ct);
        var rows = await offices
            .OrderBy(office => office.Name)
            .ThenBy(office => office.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(office => new { office.Id, office.Name })
            .ToListAsync(ct);

        var ids = rows.Select(row => row.Id).ToList();
        // Los secretos no se leen: solo si existen.
        var found = await configs
            .Where(config => ids.Contains(config.TenantId))
            .Select(config => new
            {
                config.TenantId,
                config.ProviderCode,
                config.Mode,
                config.IsActive,
                HasSecretKey = config.SecretKeyEncrypted != null,
                HasWebhookSecret = config.WebhookSecretEncrypted != null,
                config.WebhookSetup,
                config.PublishableKey,
                config.ApiBaseUrl,
                config.StatementDescriptor,
                config.SettledAtUtc,
                config.UpdatedAtUtc,
            })
            .ToListAsync(ct);
        var byOffice = found.ToLookup(config => config.TenantId);

        var items = rows.Select(row =>
            {
                var providers = byOffice[row.Id]
                    .OrderByDescending(config => config.IsActive)
                    .ThenBy(config => config.ProviderCode.ToString(), StringComparer.Ordinal)
                    .Select(config => new OfficePaymentProviderResponse(
                        config.ProviderCode.ToString(),
                        config.Mode.ToString(),
                        config.IsActive,
                        config.HasSecretKey,
                        config.HasWebhookSecret,
                        config.WebhookSetup?.ToString(),
                        IsTestMode(config.ProviderCode, config.PublishableKey, config.ApiBaseUrl),
                        config.StatementDescriptor.Value,
                        config.SettledAtUtc,
                        config.UpdatedAtUtc
                    ))
                    .ToList();
                return new OfficePaymentProvidersResponse(row.Id, row.Name, SetupOf(providers).ToString(), providers);
            })
            .ToList();
        return (items, total);
    }

    private static OfficePaymentSetup SetupOf(IReadOnlyList<OfficePaymentProviderResponse> providers) =>
        providers.Count == 0 ? OfficePaymentSetup.None
        : providers.Any(provider => provider.IsActive) ? OfficePaymentSetup.Ready
        : OfficePaymentSetup.Incomplete;

    // Stripe lo dice en la clave pública; PayPal, en la URL de sandbox.
    private static bool IsTestMode(PaymentProviderCode provider, string publishableKey, string? apiBaseUrl) =>
        provider switch
        {
            PaymentProviderCode.Stripe => publishableKey.StartsWith("pk_test_", StringComparison.Ordinal),
            PaymentProviderCode.PayPal => apiBaseUrl?.Contains("sandbox", StringComparison.OrdinalIgnoreCase) == true,
            _ => false,
        };
}
