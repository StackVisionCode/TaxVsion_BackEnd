using System.Text.Json;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Persistence;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Sessions.Commands;
using TaxVision.Auth.Application.SlotGating.Commands;
using TaxVision.Auth.Domain.Tenants;
using Wolverine;

namespace TaxVision.Auth.Application.Subscriptions.IntegrationEvents;

/// <summary>
/// Proyecta los límites del plan (TenantPlanLimits) a partir del snapshot de
/// entitlements que Subscription recalcula tras cada alta, cambio de plan, compra de
/// seats, suspensión o reactivación. Único consumer — reemplaza a los antiguos
/// SubscriptionActivated/PlanChanged/Suspended/SeatsPurchased (retirados en la fase de
/// cleanup). Idempotente (upsert).
/// </summary>
public static class TenantEntitlementsChangedConsumer
{
    private const string ModuleFeaturePrefix = "module.";

    private const string ClientPortalKey = "access.client_portal";
    private const string ClientMobileKey = "access.client_mobile";
    private const string CrmMobileKey = "access.crm_mobile";
    private const string PortalAccountsKey = "clients.max_portal_accounts";

    /// <summary>
    /// Devuelve el recálculo de asientos y, por cada aplicación perdida sin gracia (portal, app del CRM), la retirada
    /// de sus sesiones en cascada. La app del cliente se corta al vencer su gracia (mantenimiento).
    /// </summary>
    public static async Task<OutgoingMessages> Handle(
        TenantEntitlementsChangedIntegrationEvent evt,
        ITenantPlanLimitsStore planLimits,
        IUnitOfWork unitOfWork,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        using (correlation.Push(ResolveCorrelation(evt.CorrelationId, evt.EventId)))
        {
            var limits = await LoadOrCreateAsync(evt, planLimits, ct);
            var lost = ApplyEntitlements(limits, evt);
            await unitOfWork.SaveChangesAsync(ct);
            return Cascade(evt.TenantId, lost);
        }
    }

    private static OutgoingMessages Cascade(Guid tenantId, IReadOnlyList<ClientApplication> lost)
    {
        var messages = new OutgoingMessages { new RecomputeTenantSeatSlotsCommand(tenantId) };
        foreach (var application in lost)
        {
            if (application != ClientApplication.ClientMobile)
                messages.Add(new RevokeApplicationSessionsCommand(tenantId, application));
        }
        return messages;
    }

    private static async Task<TenantPlanLimits> LoadOrCreateAsync(
        TenantEntitlementsChangedIntegrationEvent evt,
        ITenantPlanLimitsStore planLimits,
        CancellationToken ct
    )
    {
        var existing = await planLimits.GetAsync(evt.TenantId, ct);
        if (existing is not null)
            return existing;

        var created = TenantPlanLimits.Create(
            evt.TenantId,
            evt.PlanCode,
            maxUsers: 0,
            maxPendingInvitations: 0,
            storageQuotaBytes: 0,
            "[]"
        );
        await planLimits.AddAsync(created, ct);
        return created;
    }

    private static IReadOnlyList<ClientApplication> ApplyEntitlements(
        TenantPlanLimits limits,
        TenantEntitlementsChangedIntegrationEvent evt
    )
    {
        var modulesJson = JsonSerializer.Serialize(ExtractEnabledModules(evt.EntitlementValues));

        // Una revisión vieja que llega tarde no pisa límites más nuevos.
        var applied = limits.ApplyRevision(
            evt.RevisionNumber,
            evt.PlanCode,
            maxUsers: ResolveMaxStaffUsers(evt),
            maxPendingInvitations: GetInt(evt.EntitlementValues, "invitations.max_pending", fallback: 0),
            storageQuotaBytes: GetLong(evt.EntitlementValues, "storage.max_bytes", fallback: 0),
            modulesJson,
            evt.SubscriptionStatus == "Suspended"
        );
        if (applied)
            limits.ApplyPortalAccountLimit(PortalAccountLimitOf(evt.EntitlementValues));

        // APP-011: sin acceso a la suscripción no hay pérdida comercial; la revisión igual avanza.
        if (!applied || !GrantsAccess(evt))
            return [];
        return limits.ApplyApplicationAccess(
            GetBool(evt.EntitlementValues, ClientPortalKey),
            GetBool(evt.EntitlementValues, ClientMobileKey),
            GetBool(evt.EntitlementValues, CrmMobileKey),
            evt.OccurredOn,
            firstSnapshot: evt.RevisionNumber <= 1
        );
    }

    // Un mensaje viejo sin GrantsAccess sigue la regla del estado (Suspended o Expired cortan).
    private static bool GrantsAccess(TenantEntitlementsChangedIntegrationEvent evt) =>
        evt.GrantsAccess ?? evt.SubscriptionStatus is not ("Suspended" or "Expired");

    // Inv. 08 F4: sin dato o ilimitado, sin tope (fallo abierto).
    private static int? PortalAccountLimitOf(IReadOnlyDictionary<string, string> entitlementValues) =>
        entitlementValues.TryGetValue(PortalAccountsKey, out var raw) && int.TryParse(raw, out var value)
            ? value
            : null;

    private static bool? GetBool(IReadOnlyDictionary<string, string> entitlementValues, string key) =>
        entitlementValues.TryGetValue(key, out var raw) && bool.TryParse(raw, out var value) ? value : null;

    private static string[] ExtractEnabledModules(IReadOnlyDictionary<string, string> entitlementValues)
    {
        var modules = new List<string>();
        foreach (var (key, value) in entitlementValues)
        {
            if (
                key.StartsWith(ModuleFeaturePrefix, StringComparison.Ordinal)
                && bool.TryParse(value, out var enabled)
                && enabled
            )
                modules.Add(key[ModuleFeaturePrefix.Length..]);
        }

        return modules.ToArray();
    }

    /// <summary>Cupo de usuarios STAFF a proyectar en <c>TenantPlanLimits.MaxUsers</c>. Prefiere
    /// <c>MaxStaffUsers</c> (efectivo = `seats.max` incluido + asientos staff comprados, calculado por
    /// Subscription). Si el mensaje es viejo y no lo trae, cae a `seats.max` (el cupo incluido del plan) —
    /// NUNCA a <c>SeatCount</c>, que arranca en 0 y bloquearía toda invitación (bug histórico).</summary>
    private static int ResolveMaxStaffUsers(TenantEntitlementsChangedIntegrationEvent evt) =>
        evt.MaxStaffUsers is { } cap && cap > 0 ? cap : GetInt(evt.EntitlementValues, "seats.max", fallback: 0);

    private static int GetInt(IReadOnlyDictionary<string, string> entitlementValues, string key, int fallback) =>
        entitlementValues.TryGetValue(key, out var raw) && int.TryParse(raw, out var value) ? value : fallback;

    private static long GetLong(IReadOnlyDictionary<string, string> entitlementValues, string key, long fallback) =>
        entitlementValues.TryGetValue(key, out var raw) && long.TryParse(raw, out var value) ? value : fallback;

    private static string ResolveCorrelation(string correlationId, Guid eventId) =>
        string.IsNullOrWhiteSpace(correlationId) ? eventId.ToString("N") : correlationId;
}
