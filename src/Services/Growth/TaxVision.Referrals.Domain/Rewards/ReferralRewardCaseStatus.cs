namespace TaxVision.Referrals.Domain.Rewards;

public enum ReferralRewardCaseStatus
{
    Requested,
    PendingGrant,
    Granted,
    Vested,
    ClawbackPending,
    Reversed,
    Failed,
    Cancelled,
    ManualReview,

    /// <summary>El reembolso llegó pasada la ventana de reversa: el premio se queda (D-90).</summary>
    ReversalExpired,

    /// <summary>Un operador dio la reversa por perdida tras la revisión manual.</summary>
    ReversalWrittenOff,
}
