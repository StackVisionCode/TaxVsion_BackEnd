using System.Text.Json;
using BuildingBlocks.Results;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Domain.Tenants;

namespace TaxVision.Auth.Application.Tenants.Queries;

public sealed record TenantLimitsResponse(
    string? PlanCode,
    int? MaxUsers,
    int ActiveUsers,
    int PendingInvitations,
    int? AvailableSeats,
    int? MaxPendingInvitations,
    long? StorageQuotaBytes,
    bool IsSuspendedForBilling,
    IReadOnlyList<string> EnabledModules,
    // Inv. 05 A7: estado, gracia y a cuántos afecta cada aplicación vendida.
    IReadOnlyList<TenantApplicationView>? Applications = null
);

/// <summary>
/// Una aplicación vendida de la oficina. <see cref="State"/>: <c>Allowed</c>, <c>Grace</c> o <c>NotIncluded</c>
/// (el derecho contratado, sin el interruptor). <see cref="PortalAccounts"/>: cuentas de cliente activas (0 en la
/// app del CRM); <see cref="ActiveSessions"/>: sesiones vivas de esa aplicación. Conteos, sin datos personales.
/// </summary>
public sealed record TenantApplicationView(
    string Application,
    string State,
    DateTime? GraceEndsAtUtc,
    int PortalAccounts,
    int ActiveSessions
);

public sealed record GetTenantLimitsQuery(Guid TenantId);

public static class GetTenantLimitsHandler
{
    public static async Task<Result<TenantLimitsResponse>> Handle(
        GetTenantLimitsQuery query,
        ITenantPlanLimitsStore planLimits,
        IUserRepository users,
        IInvitationRepository invitations,
        IApplicationAccessQueries applicationAccess,
        CancellationToken ct
    )
    {
        var activeUsers = await users.CountActiveAsync(query.TenantId, ct);
        var pending = await invitations.CountPendingAsync(query.TenantId, ct);

        var limits = await planLimits.GetAsync(query.TenantId, ct);
        var applications = await ApplicationsAsync(
            query.TenantId,
            limits?.ApplicationAccess ?? TenantApplicationAccess.Inherited,
            applicationAccess,
            ct
        );
        if (limits is null)
        {
            return Result.Success(
                new TenantLimitsResponse(null, null, activeUsers, pending, null, null, null, false, [], applications)
            );
        }

        var modules = JsonSerializer.Deserialize<List<string>>(limits.EnabledModulesJson) ?? [];
        return Result.Success(
            new TenantLimitsResponse(
                limits.PlanCode,
                limits.MaxUsers,
                activeUsers,
                pending,
                Math.Max(0, limits.MaxUsers - activeUsers - pending),
                limits.MaxPendingInvitations,
                limits.StorageQuotaBytes,
                limits.IsSuspendedForBilling,
                modules,
                applications
            )
        );
    }

    private static async Task<IReadOnlyList<TenantApplicationView>> ApplicationsAsync(
        Guid tenantId,
        TenantApplicationAccess access,
        IApplicationAccessQueries queries,
        CancellationToken ct
    )
    {
        var now = DateTime.UtcNow;
        var portalAccounts = await queries.CountActivePortalAccountsAsync(tenantId, ct);
        var views = new List<TenantApplicationView>();
        foreach (var application in ClientApplicationCodes.Sold)
        {
            var status = access.Resolve(application, now);
            var sessions = await queries.CountActiveSessionsAsync(
                tenantId,
                ClientApplicationResolver.SessionScopeOf(application),
                ct
            );
            var accounts = application == ClientApplication.CrmMobile ? 0 : portalAccounts;
            views.Add(
                new TenantApplicationView(
                    ClientApplicationCodes.Code(application),
                    status.State.ToString(),
                    status.GraceEndsAtUtc,
                    accounts,
                    sessions
                )
            );
        }
        return views;
    }
}
