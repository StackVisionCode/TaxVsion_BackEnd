using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.TenantTimeZones;
using Microsoft.EntityFrameworkCore;
using TaxVision.Wallet.Domain.Permissions;
using TaxVision.Wallet.Domain.RateLimiting;
using TaxVision.Wallet.Domain.Reservations;
using TaxVision.Wallet.Domain.Settings;
using TaxVision.Wallet.Domain.Wallet;
using WalletAccount = TaxVision.Wallet.Domain.Wallet.Wallet;

namespace TaxVision.Wallet.Infrastructure.Persistence.Purge;

/// <summary>
/// V2-F5-L11: borra los datos de una oficina en la base de Wallet. El libro mayor se conserva (registro legal);
/// ninguna tabla depende de él por FK y cada asiento lleva su saldo resultante, así que el resto se borra.
/// </summary>
public sealed class WalletTenantPurgeParticipant(WalletDbContext db) : ITenantPurgeParticipant
{
    public const string ServiceName = "Wallet";

    public string Service => ServiceName;

    /// <summary>Lo que se borra.</summary>
    public static IReadOnlyList<Type> PurgedEntities { get; } =
    [
        typeof(WalletReservation),
        typeof(WalletTopUp),
        typeof(FundingCredit),
        typeof(WalletSettingsChange),
        typeof(WalletSettings),
        typeof(WalletAccount),
        typeof(TenantTimeZoneProjection),
        typeof(UserPermissionsProjection),
        typeof(RolePermissionsProjection),
        typeof(TenantPlanCodeProjection),
    ];

    /// <summary>Lo que se conserva, con su motivo.</summary>
    public static IReadOnlyDictionary<Type, string> RetainedEntities { get; } =
        new Dictionary<Type, string>
        {
            // Registro legal (movimientos de dinero), decisión del dueño.
            [typeof(LedgerEntry)] = TenantPurgeLegalExceptions.LegalRecords,
        };

    public async Task<TenantPurgeOutcome> PurgeAsync(Guid tenantId, CancellationToken ct)
    {
        long deleted = await ByTenant<WalletReservation>(tenantId, ct);
        deleted += await ByTenant<WalletTopUp>(tenantId, ct);
        deleted += await ByTenant<FundingCredit>(tenantId, ct);
        deleted += await ByTenant<WalletSettingsChange>(tenantId, ct);
        deleted += await ByTenant<WalletSettings>(tenantId, ct);
        deleted += await ByTenant<WalletAccount>(tenantId, ct);
        deleted += await ByTenant<TenantTimeZoneProjection>(tenantId, ct);
        deleted += await ByTenant<UserPermissionsProjection>(tenantId, ct);
        deleted += await ByTenant<RolePermissionsProjection>(tenantId, ct);
        deleted += await ByTenant<TenantPlanCodeProjection>(tenantId, ct);
        return new TenantPurgeOutcome(
            deleted,
            RetainedLegalExceptions: TenantPurgeLegalExceptions.CodesFor(ServiceName)
        );
    }

    private Task<int> ByTenant<T>(Guid tenantId, CancellationToken ct)
        where T : class =>
        db.Set<T>()
            .IgnoreQueryFilters()
            .Where(e => EF.Property<Guid>(e, "TenantId") == tenantId)
            .ExecuteDeleteAsync(ct);
}
