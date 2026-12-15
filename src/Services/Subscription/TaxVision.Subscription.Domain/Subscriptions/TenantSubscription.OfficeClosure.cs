using TaxVision.Subscription.Domain.Settings;

namespace TaxVision.Subscription.Domain.Subscriptions;

/// <summary>Qué toca hoy en el cierre de una oficina que canceló o no pagó.</summary>
public enum OfficeClosureStepKind
{
    None,
    Notice,
    Close,
}

/// <summary>Paso del cierre: aviso (con los días que faltan) o pedido de cierre.</summary>
public sealed record OfficeClosureStep(
    OfficeClosureStepKind Kind,
    DateTime? ClosesAtUtc = null,
    int? DaysBefore = null,
    string? Cause = null
)
{
    public static readonly OfficeClosureStep None = new(OfficeClosureStepKind.None);
}

/// <summary>Plazos del cierre (D-12 y D-78), leídos de la base.</summary>
public sealed record OfficeClosurePolicy(
    int UnpaidGraceDays,
    int ExportWindowDays,
    int TrialExportWindowDays = PlatformCommercialSettings.DefaultTrialExpiredClosureDays
);

public static class OfficeClosureCauses
{
    public const string Cancelled = "Cancelled";
    public const string NonPayment = "NonPayment";
    public const string TrialExpired = "TrialExpired";
}

/// <summary>
/// CP-03 (D-12): fin de la relación por cancelación o por impago. Desde que la oficina canceló, o desde los
/// <see cref="OfficeClosurePolicy.UnpaidGraceDays"/> días sin pagar, tiene <see cref="OfficeClosurePolicy.ExportWindowDays"/>
/// días para exportar; se avisa a 30, 7 y 1 día del cierre y, al llegar la fecha, se pide el cierre de la oficina (que
/// entra en la purga de siempre). Una oficina que volvió a pagar o se reactivó no tiene fecha de cierre.
/// D-78: la prueba gratuita que vence sin pago no es impago; tiene <see cref="OfficeClosurePolicy.TrialExportWindowDays"/>
/// días desde el fin de la prueba, con avisos a 7 y 1 día.
/// </summary>
public sealed partial class TenantSubscription
{
    /// <summary>Días antes del cierre en que sale cada aviso.</summary>
    public static readonly int[] ClosureNoticeDays = [30, 7, 1];

    /// <summary>Avisos de la prueba vencida (D-78).</summary>
    public static readonly int[] TrialClosureNoticeDays = [7, 1];

    // Suspensiones por cobro; la de un operador (política) la decide TaxOffix y no cuenta.
    private static readonly HashSet<string> PaymentSuspensionReasons = new(StringComparer.Ordinal)
    {
        "RenewalFailed",
        "RenewalOverdue",
    };

    /// <summary>Fecha de cierre anotada en la última pasada (cambia si la oficina vuelve a caer en otra fecha).</summary>
    public DateTime? ClosureDueAtUtc { get; private set; }

    /// <summary>El aviso más cercano al cierre que ya salió (30, 7 o 1).</summary>
    public int? ClosureNoticeDaysSent { get; private set; }

    public DateTime? ClosureRequestedAtUtc { get; private set; }

    /// <summary>Desde cuándo corre la ventana de exportación y por qué; null si la oficina está al día.</summary>
    public (DateTime StartsAtUtc, string Cause)? OfficeClosureWindowStart(int unpaidGraceDays)
    {
        // TaxOffix ya cerró la oficina por su cuenta: la purga corre por el cierre.
        if (CancellationReason == TenantClosedReason)
            return null;

        if (Status == SubscriptionStatus.Cancelled && CancelledAtUtc is { } cancelledAt)
            return (cancelledAt, OfficeClosureCauses.Cancelled);

        if (Status == SubscriptionStatus.Expired && CancelledAtUtc is { } cancelled)
            return (ExpiredAtUtc ?? cancelled, OfficeClosureCauses.Cancelled);

        // D-78: la prueba que venció sin pago no es impago; el plazo corre desde el fin de la prueba.
        if (Status == SubscriptionStatus.Expired && SuspensionReason is null && TrialEndsAtUtc is { } trialEnd)
            return (trialEnd, OfficeClosureCauses.TrialExpired);

        var unpaid =
            Status == SubscriptionStatus.PastDue
            || (
                Status is SubscriptionStatus.Suspended or SubscriptionStatus.Expired
                && (SuspensionReason is null || PaymentSuspensionReasons.Contains(SuspensionReason))
            );
        if (!unpaid)
            return null;

        // Sin pagar desde el fin del período que nadie pagó.
        return (CurrentPeriodEndUtc.AddDays(unpaidGraceDays), OfficeClosureCauses.NonPayment);
    }

    /// <summary>
    /// Una pasada del job: anota la fecha de cierre y devuelve lo que toca hoy (como mucho un aviso o el pedido de
    /// cierre). Cada aviso sale una sola vez; si la oficina volvió a pagar, no hay nada que hacer.
    /// </summary>
    public OfficeClosureStep AdvanceOfficeClosure(DateTime nowUtc, OfficeClosurePolicy policy)
    {
        if (ClosureRequestedAtUtc is not null)
            return OfficeClosureStep.None;

        if (OfficeClosureWindowStart(policy.UnpaidGraceDays) is not { } window)
        {
            // Volvió a pagar o se reactivó: se olvida la fecha anotada.
            if (ClosureDueAtUtc is not null)
            {
                ClosureDueAtUtc = null;
                ClosureNoticeDaysSent = null;
            }
            return OfficeClosureStep.None;
        }

        // La oficina pidió sus datos y espera respuesta: ni avisos ni cierre.
        if (IsExportRequestPending)
            return OfficeClosureStep.None;

        var trial = window.Cause == OfficeClosureCauses.TrialExpired;
        var closesAt = ExtendClosure(
            window.StartsAtUtc.AddDays(trial ? policy.TrialExportWindowDays : policy.ExportWindowDays)
        );
        if (ClosureDueAtUtc != closesAt)
        {
            ClosureDueAtUtc = closesAt;
            ClosureNoticeDaysSent = null;
        }

        if (nowUtc >= closesAt)
        {
            ClosureRequestedAtUtc = nowUtc;
            UpdatedAtUtc = nowUtc;
            return new OfficeClosureStep(OfficeClosureStepKind.Close, closesAt, Cause: window.Cause);
        }

        // El aviso que toca es el más cercano al cierre que ya se alcanzó y no salió.
        var daysLeft = (closesAt - nowUtc).TotalDays;
        var due = (trial ? TrialClosureNoticeDays : ClosureNoticeDays)
            .Where(days => daysLeft <= days && (ClosureNoticeDaysSent is null || days < ClosureNoticeDaysSent))
            .DefaultIfEmpty()
            .Min();
        if (due == 0)
            return OfficeClosureStep.None;

        ClosureNoticeDaysSent = due;
        UpdatedAtUtc = nowUtc;
        return new OfficeClosureStep(OfficeClosureStepKind.Notice, closesAt, due, window.Cause);
    }
}
