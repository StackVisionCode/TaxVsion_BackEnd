using TaxVision.Subscription.Domain.Renewals;

namespace TaxVision.Subscription.Domain.Subscriptions;

/// <summary>Qué cambió al aplicar el estado de la oficina: si hay que guardar y qué cobros ya no se reintentan.</summary>
public sealed record TenantStatusOutcome(bool Changed, bool HoldChanged, IReadOnlyList<string> StoppedChargeKeys)
{
    public static readonly TenantStatusOutcome None = new(false, false, []);
}

public sealed partial class TenantSubscription
{
    /// <summary>Motivo de la cancelación al fin del período cuando la plataforma cierra la oficina.</summary>
    public const string TenantClosedReason = "TenantClosed";

    /// <summary>
    /// Estado administrativo completo de la oficina (Tenant): retiene o libera el cobro, corta los reintentos de cobro
    /// en curso mientras está retenido y, si se cerró, cancela al fin del período. Un estado más viejo que el último
    /// aplicado no hace nada; repetir el mismo no cambia nada.
    /// </summary>
    public TenantStatusOutcome ApplyTenantAdministrativeStatus(
        bool tenantIsActive,
        bool tenantIsClosed,
        long? tenantVersion,
        DateTime nowUtc
    )
    {
        if (tenantVersion < BillingHoldTenantVersion)
            return TenantStatusOutcome.None;

        var holdChanged = ApplyTenantStatus(tenantIsActive, tenantVersion, nowUtc);
        var stoppedKeys = IsBillingHeld ? StopRenewalRetriesWhileHeld() : [];
        var closed = tenantIsClosed && CloseForTenantClosure(nowUtc);
        // La versión se guarda aunque no cambie nada más: un mensaje más viejo ya no la pisa.
        var newerVersion =
            tenantVersion is not null && (BillingHoldTenantVersion is null || tenantVersion > BillingHoldTenantVersion);
        if (newerVersion)
            BillingHoldTenantVersion = tenantVersion;

        var changed = holdChanged || stoppedKeys.Count > 0 || closed || newerVersion;
        if (changed)
            UpdatedAtUtc = nowUtc;
        return new TenantStatusOutcome(changed, holdChanged, stoppedKeys);
    }

    /// <summary>
    /// La plataforma cerró la oficina: la suscripción no se renueva más y termina al fin del período, sin cobro
    /// futuro. No se anuncia: la oficina cerrada no recibe avisos de cancelación. Idempotente.
    /// </summary>
    public bool CloseForTenantClosure(DateTime nowUtc)
    {
        if (CancelAtPeriodEnd || !IsOneOf(Status, SubscriptionStatus.Trialing, SubscriptionStatus.Active))
            return false;

        CancelAtPeriodEnd = true;
        CancellationScheduledAtUtc = nowUtc;
        CancellationReason = TenantClosedReason;
        UpdatedAtUtc = nowUtc;
        return true;
    }

    /// <summary>
    /// El cobro de esa clave se cortó por una retención que ya se liberó: PaymentApp lo canceló, así que la
    /// renovación tiene que salir con otra clave.
    /// </summary>
    public bool IsRenewalKeyStoppedByReleasedHold(string idempotencyKey) =>
        !IsBillingHeld
        && BillingHoldReleasedAtUtc is not null
        && FindRenewalByKey(idempotencyKey) is { Status: RenewalStatus.Cancelled };

    // Con el cobro retenido, el reintento que PaymentApp tenía agendado ya no debe salir.
    private List<string> StopRenewalRetriesWhileHeld()
    {
        var keys = new List<string>();
        foreach (var renewal in _renewals)
        {
            if (renewal.Status == RenewalStatus.RetryScheduled && renewal.CancelAutomaticCharge().IsSuccess)
                keys.Add(renewal.IdempotencyKey);
        }

        return keys;
    }
}
